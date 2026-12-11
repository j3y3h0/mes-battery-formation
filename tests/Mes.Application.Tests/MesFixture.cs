using Mes.Application.Abstractions;
using Mes.Application.Audit;
using Mes.Application.Inventory;
using Mes.Application.MasterData;
using Mes.Application.Monitoring;
using Mes.Application.Performance;
using Mes.Application.Quality;
using Mes.Application.Shopfloor;
using Mes.Application.Tracking;
using Mes.Application.WorkOrders;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Security;
using Mes.Infrastructure;
using Mes.Infrastructure.Persistence;
using Mes.Infrastructure.Seed;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

/// <summary>
/// SQLite in-memory + 시드 + 결정적 시계/ID. 테스트마다 새 DB.
/// 서비스는 매번 새 DbContext 로 만들어 "요청 단위" 를 흉내낸다(추적 상태 누수 방지).
/// </summary>
public sealed class MesFixture : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero); // KST 09:00 (주간)
    private readonly SqliteConnection? _conn;
    private readonly string? _sqlServer;

    public MesFixture()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();
        using var db = NewDb();
        db.Database.EnsureCreated();
        FactorySeed.EnsureSeededAsync(db, Start).GetAwaiter().GetResult();
    }

    /// <summary>MSSQL(23단계): 연결 문자열의 DB 를 마이그레이션으로 만든다(EnsureCreated 아님). Dispose 에서 DB 삭제.</summary>
    private MesFixture(string sqlServerConnection)
    {
        _sqlServer = sqlServerConnection;
        using var db = NewDb();
        db.Database.Migrate();
        FactorySeed.EnsureSeededAsync(db, Start).GetAwaiter().GetResult();
    }

    public static MesFixture ForSqlServer(string connectionString) => new(connectionString);

    public bool IsSqlServer => _sqlServer is not null;

    public ManualClock Clock { get; } = new(Start);
    public SequentialIdGenerator Ids { get; } = new();
    public FixedCurrentUser User { get; } = new(Users.Supervisor);

    public MesDbContext NewDb()
    {
        var o = new DbContextOptionsBuilder<MesDbContext>();
        if (_sqlServer is not null) DependencyInjection.ConfigureDb(o, DatabaseProvider.SqlServer, _sqlServer);
        else DependencyInjection.ConfigureSqlite(o, _conn!);
        return new MesDbContext(o.Options);
    }

    public T As<T>(UserContext u, Func<MesDbContext, T> make)
    {
        User.User = u;
        return make(NewDb());
    }

    public MasterDataService MasterData(UserContext u) => As(u, db => new MasterDataService(db, Clock, User));
    public WorkOrderService WorkOrders(UserContext? u = null) => As(u ?? Users.Supervisor, db => new WorkOrderService(db, Clock, User, Ids));
    public TrackingService Tracking(UserContext? u = null) => As(u ?? Users.Supervisor, db => NewTracking(db));
    public EquipmentEventService Events() => As(UserContext.System, db => new EquipmentEventService(db, Clock, Ids, NewTracking(db), Notifier));
    public DowntimeService Downtime(UserContext? u = null) => As(u ?? Users.Operator, db => new DowntimeService(db, Clock, User));
    public AlarmService Alarms(UserContext? u = null) => As(u ?? Users.Operator, db => new AlarmService(db, Clock, User));
    public SpcService Spc(UserContext? u = null) => As(u ?? Users.Quality, db => new SpcService(db, Clock, User, Ids));
    public StationService Station(UserContext? u = null) => As(u ?? Users.Operator, db => new StationService(db, Clock, User, new EquipmentEventService(db, Clock, Ids, NewTracking(db), Notifier)));
    public Mes.Application.Terminals.TerminalService Terminals(UserContext? u = null) => As(u ?? Users.Admin, db => new Mes.Application.Terminals.TerminalService(db, Clock, User));
    public OeeService Oee() => new(NewDb(), Clock);
    public AuditQueryService Audit(UserContext u) => As(u, db => new AuditQueryService(db, Clock, User));
    public InventoryService Inventory() => new(NewDb(), Ids);
    public Mes.Application.Measurements.MeasurementIngestService Measurements() => new(NewDb(), Clock);

    public RecordingNotifier Notifier { get; } = new();

    private TrackingService NewTracking(MesDbContext db) =>
        new(db, Clock, User, new InventoryService(db, Ids), new SpcService(db, Clock, User, Ids));

    public void Dispose()
    {
        if (_sqlServer is not null)
        {
            using var db = NewDb();
            db.Database.EnsureDeleted();
        }
        _conn?.Dispose();
    }

    // ---- 시나리오 헬퍼 ----
    private int _evt;

    public EquipmentEventDto Evt(string eq, EquipmentEventType t, int? state = null, string? alarm = null, string? tray = null,
        IReadOnlyList<CellValues>? cells = null, long? cycle = null, string? key = null) =>
        new(key ?? $"{eq}:{t}:{Interlocked.Increment(ref _evt)}", eq, t, Clock.UtcNow, Clock.UtcNow, _evt, state, alarm, cycle, tray, cells);

    public static IReadOnlyDictionary<string, double> GoodSetpoints() =>
        FormationRecipeParameters.StandardP55().ToDictionary(p => p.Name, p => p.Target);

    public async Task<string> ReleasedErpOrderAsync(string erpNo = "PO-1001", int qty = 3200)
    {
        var wo = await WorkOrders().ReceiveFromErpAsync(new ErpWorkOrderDto(erpNo, FactorySeed.Item, qty, new DateOnly(2026, 12, 1), "F1", "RELEASED"));
        await WorkOrders().ReleaseAsync(wo.No);
        return wo.No;
    }

    public static IReadOnlyList<string> CellIds(string prefix, int n = 32) =>
        Enumerable.Range(1, n).Select(i => $"{prefix}{i:D6}").ToList();
}

public static class Users
{
    public static readonly UserContext Operator = new("op.park", new HashSet<Role> { Role.Operator });
    public static readonly UserContext Supervisor = new("sv.choi", new HashSet<Role> { Role.Supervisor });
    public static readonly UserContext Quality = new("qa.lee", new HashSet<Role> { Role.Quality });
    public static readonly UserContext Quality2 = new("qa.jung", new HashSet<Role> { Role.Quality });
    public static readonly UserContext Maintenance = new("maint.kim", new HashSet<Role> { Role.Maintenance });
    public static readonly UserContext Admin = new("admin.it", new HashSet<Role> { Role.Admin });
}

public sealed class RecordingNotifier : IRealtimeNotifier
{
    public List<string> Calls { get; } = new();
    public Task EquipmentStatusChanged(string equipmentId, string state, DateTimeOffset since, CancellationToken ct = default) { Calls.Add($"status:{equipmentId}:{state}"); return Task.CompletedTask; }
    public Task AlarmRaised(Guid alarmId, string equipmentId, string code, string severity, string description, DateTimeOffset at, CancellationToken ct = default) { Calls.Add($"alarm:{equipmentId}:{code}"); return Task.CompletedTask; }
    public Task ProductionUpdated(string equipmentId, int total, int good, DateTimeOffset at, CancellationToken ct = default) { Calls.Add($"prod:{equipmentId}:{total}"); return Task.CompletedTask; }
    public Task DowntimeReasonRequested(Guid downtimeId, string equipmentId, DateTimeOffset dueAt, CancellationToken ct = default) { Calls.Add($"downtime:{equipmentId}"); return Task.CompletedTask; }
}
