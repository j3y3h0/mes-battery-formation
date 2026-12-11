using System.Diagnostics;
using Mes.Application.Abstractions;
using Mes.Application.Measurements;
using Mes.Application.Tracking;
using Mes.Application.WorkOrders;
using Mes.Collector.Measurements;
using Mes.Collector.MesApi;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Mes.Equipment.Simulator.Model;
using Mes.Infrastructure;
using Mes.Infrastructure.Measurements;
using Mes.Infrastructure.Persistence;
using Mes.Infrastructure.Seed;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Mes.PerfLab;

/// <summary>
/// 22단계 실측: 충방전 원시 곡선 수집 처리량.
///  ① 파일 파싱(수집기, MES 호출 없음) ② MES 저장(EF AddRange) ③ MES 저장(SqlBulkCopy, MSSQL 만)
/// 트레이 1개 = 32셀 × 2,161포인트(10초 간격, 6시간) = 69,152 포인트.
/// </summary>
public static class IngestBenchmark
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    public static async Task<List<string>> RunAsync(string provider, string? connectionString, int trays, int batchSize, string workDir)
    {
        var lines = new List<string>();
        var curveDir = Path.Combine(workDir, "curves");
        Directory.CreateDirectory(curveDir);
        var catalog = new TrayCatalog(42);
        var sw = Stopwatch.StartNew();
        for (var i = 1; i <= trays; i++)
            CurveFileWriter.Write(curveDir, 42, "CHG-01", catalog.Get($"T{i:D4}"), Start.AddHours(i), FormationSetpoints.Standard, 10);
        lines.Add($"파일 생성(시뮬레이터): {trays}개, {sw.Elapsed.TotalSeconds:F2}s, 파일 합계 {Directory.GetFiles(curveDir).Sum(f => new FileInfo(f).Length) / 1024 / 1024}MB");

        // ① 파싱만
        var counter = new CountingGateway();
        var parseDir = Path.Combine(workDir, "parse");
        CopyDir(curveDir, parseDir);
        sw.Restart();
        var parsed = await new CurveFileIngestor(parseDir, counter, batchSize).ProcessPendingAsync(default);
        var parseSec = sw.Elapsed.TotalSeconds;
        lines.Add($"① 수집기 파일 파싱·배치화: {parsed.Points:N0} pts / {parseSec:F2}s = {parsed.Points / parseSec:N0} pts/s (배치 {batchSize})");

        // ② / ③ MES 저장
        var writers = new List<(string Name, IMeasurementWriter Writer)> { ("EF AddRange", new EfMeasurementWriter()) };
        if (provider == "mssql") writers.Add(("SqlBulkCopy", new SqlBulkMeasurementWriter()));
        foreach (var (name, writer) in writers)
        {
            await using var env = await MesEnv.CreateAsync(provider, connectionString, workDir);
            for (var i = 1; i <= trays; i++) await env.ReceiveTrayAsync($"T{i:D4}", i);
            var gw = new IngestGateway(env, writer);
            var dir = Path.Combine(workDir, $"ingest-{name.Replace(' ', '-')}");
            CopyDir(curveDir, dir);
            sw.Restart();
            var r = await new CurveFileIngestor(dir, gw, batchSize).ProcessPendingAsync(default);
            var sec = sw.Elapsed.TotalSeconds;
            await using var db = env.NewDb();
            var stored = await db.MeasurementPoints.LongCountAsync();
            lines.Add($"{(name == "EF AddRange" ? "②" : "③")} MES 저장 [{provider}, {name}]: {stored:N0} pts / {sec:F2}s = {stored / sec:N0} pts/s (배치당 평균 {sec * 1000 / r.Batches:F0}ms)");
            if (stored != r.Points) lines.Add($"   ⚠️ 저장 건수 불일치: 보냄 {r.Points}, 저장 {stored}");
        }
        return lines;
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from, "*.csv")) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), overwrite: true);
    }

    private sealed class CountingGateway : IMesGateway
    {
        public Task<EquipmentEventResult> SendEventAsync(EquipmentEventDto e, CancellationToken ct) => throw new NotSupportedException();
        public Task<StartPermitResponse> RequestStartPermitAsync(StartPermitRequest req, CancellationToken ct) => throw new NotSupportedException();
        public Task<MeasurementBatchResult> SendMeasurementsAsync(MeasurementBatchDto batch, CancellationToken ct) =>
            Task.FromResult(new MeasurementBatchResult(batch.BatchId, EventHandleOutcome.Processed, batch.Points.Count, 0));
    }

    private sealed class IngestGateway : IMesGateway
    {
        private readonly MesEnv _env;
        private readonly IMeasurementWriter _writer;

        public IngestGateway(MesEnv env, IMeasurementWriter writer)
        {
            _env = env;
            _writer = writer;
        }

        public Task<EquipmentEventResult> SendEventAsync(EquipmentEventDto e, CancellationToken ct) => throw new NotSupportedException();
        public Task<StartPermitResponse> RequestStartPermitAsync(StartPermitRequest req, CancellationToken ct) => throw new NotSupportedException();

        public async Task<MeasurementBatchResult> SendMeasurementsAsync(MeasurementBatchDto batch, CancellationToken ct)
        {
            await using var db = _env.NewDb(); // 요청 단위 DbContext(API 와 같은 조건)
            return await new MeasurementIngestService(db, _env.Clock, _writer).IngestAsync(batch, ct);
        }
    }
}

/// <summary>성능 측정용 MES 환경(새 DB + 시드).</summary>
public sealed class MesEnv : IAsyncDisposable
{
    private readonly DatabaseProvider _provider;
    private readonly string _cs;
    private readonly SqliteConnection? _keepAlive;

    private MesEnv(DatabaseProvider provider, string cs, SqliteConnection? keepAlive)
    {
        _provider = provider;
        _cs = cs;
        _keepAlive = keepAlive;
    }

    public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
    /// <summary>환경 전체에서 하나(요청마다 새로 만들면 ID 가 겹친다).</summary>
    public IIdGenerator Ids { get; } = new GuidIdGenerator();
    public string? WorkOrderNo { get; private set; }

    public static async Task<MesEnv> CreateAsync(string provider, string? connectionString, string workDir)
    {
        MesEnv env;
        if (provider == "mssql")
        {
            var cs = connectionString ?? throw new ArgumentException("MSSQL 연결 문자열이 필요합니다(MES_MSSQL_CONNECTION).");
            env = new MesEnv(DatabaseProvider.SqlServer, cs, null);
            await using var db = env.NewDb();
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync(); // 운영과 같은 스키마(마이그레이션 + SP)
        }
        else
        {
            var file = Path.Combine(workDir, $"perf-{Environment.TickCount64}.db");
            var cs = $"Data Source={file};Pooling=True";
            env = new MesEnv(DatabaseProvider.Sqlite, cs, null);
            await using var db = env.NewDb();
            await db.Database.EnsureCreatedAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
        await using (var db = env.NewDb()) await FactorySeed.EnsureSeededAsync(db, env.Clock.UtcNow);
        await using (var db = env.NewDb())
        {
            var user = new FixedCurrentUser(new UserContext("perf", new HashSet<Role> { Role.Supervisor }));
            var wo = await new WorkOrderService(db, env.Clock, user, env.Ids).ReceiveFromErpAsync(
                new ErpWorkOrderDto("PO-PERF", FactorySeed.Item, 1_000_000, new DateOnly(2026, 12, 1), "F1", "RELEASED"));
            env.WorkOrderNo = wo.No;
        }
        await using (var db = env.NewDb())
        {
            var user = new FixedCurrentUser(new UserContext("perf", new HashSet<Role> { Role.Supervisor }));
            await new WorkOrderService(db, env.Clock, user, env.Ids).ReleaseAsync(env.WorkOrderNo!);
        }
        return env;
    }

    public MesDbContext NewDb()
    {
        var o = new DbContextOptionsBuilder<MesDbContext>();
        DependencyInjection.ConfigureDb(o, _provider, _cs);
        return new MesDbContext(o.Options);
    }

    public async Task ReceiveTrayAsync(string trayId, int n)
    {
        await using var db = NewDb();
        var user = new FixedCurrentUser(new UserContext("perf", new HashSet<Role> { Role.Operator }));
        var ids = Ids;
        var tracking = new TrackingService(db, Clock, user, new Mes.Application.Inventory.InventoryService(db, ids), new Mes.Application.Quality.SpcService(db, Clock, user, ids));
        await tracking.ReceiveTrayAsync(new TrayReceiveRequest(trayId, WorkOrderNo!, Enumerable.Range(1, 32).Select(s => $"CF1261201{n:D3}{s:D3}").ToList()));
    }

    public ValueTask DisposeAsync()
    {
        _keepAlive?.Dispose();
        return ValueTask.CompletedTask;
    }
}
