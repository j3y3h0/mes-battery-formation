using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Domain.Common;
using Mes.Domain.Downtime;
using Mes.Domain.Inventory;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Quality;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Mes.Domain.WorkOrders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Mes.Infrastructure.Persistence;

/// <summary>
/// MES DbContext. 운영은 MSSQL, 테스트·데모는 SQLite.
/// 제공자 차이:
///  - SQLite 는 DateTimeOffset 비교/정렬을 SQL 로 번역하지 못해 long(UTC ticks)으로 변환해 저장.
///  - RowVersion(낙관적 동시성)은 MSSQL 에서만 활성화.
/// </summary>
public sealed class MesDbContext : DbContext, IMesDbContext
{
    public MesDbContext(DbContextOptions<MesDbContext> options) : base(options) { }

    public DbSet<Item> Items => Set<Item>();
    public DbSet<Routing> Routings => Set<Routing>();
    public DbSet<Equipment> Equipment => Set<Equipment>();
    public DbSet<ReasonCode> ReasonCodes => Set<ReasonCode>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<Cell> Cells => Set<Cell>();
    public DbSet<CellHistory> CellHistory => Set<CellHistory>();
    public DbSet<Tray> Trays => Set<Tray>();
    public DbSet<TrayLoad> TrayLoads => Set<TrayLoad>();
    public DbSet<GradingCriteria> GradingCriteria => Set<GradingCriteria>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<DowntimeEvent> DowntimeEvents => Set<DowntimeEvent>();
    public DbSet<AlarmDefinition> AlarmDefinitions => Set<AlarmDefinition>();
    public DbSet<Alarm> Alarms => Set<Alarm>();
    public DbSet<EquipmentStatus> EquipmentStatuses => Set<EquipmentStatus>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ProcessedEquipmentEvent> ProcessedEquipmentEvents => Set<ProcessedEquipmentEvent>();
    public DbSet<ProductionCountRecord> ProductionCounts => Set<ProductionCountRecord>();
    public DbSet<CellMeasurementSummary> CellMeasurements => Set<CellMeasurementSummary>();
    public DbSet<MeasurementPoint> MeasurementPoints => Set<MeasurementPoint>();
    public DbSet<DailyProductionSummary> DailyProductionSummaries => Set<DailyProductionSummary>();
    public DbSet<CellTraceSummary> CellTraceSummaries => Set<CellTraceSummary>();
    public DbSet<IntegrationState> IntegrationStates => Set<IntegrationState>();
    public DbSet<StockReconciliationLine> StockReconciliationLines => Set<StockReconciliationLine>();
    public DbSet<SpcCharacteristic> SpcCharacteristics => Set<SpcCharacteristic>();
    public DbSet<SpcSample> SpcSamples => Set<SpcSample>();
    public DbSet<HoldRecommendation> HoldRecommendations => Set<HoldRecommendation>();
    public DbSet<TerminalRelease> TerminalReleases => Set<TerminalRelease>();
    public DbSet<TerminalProfile> TerminalProfiles => Set<TerminalProfile>();
    public DbSet<TerminalCheckIn> TerminalCheckIns => Set<TerminalCheckIn>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProjectCellTraceAsync(async: false, default).GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await ProjectCellTraceAsync(async: true, cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// 24단계: 바뀐 셀의 추적 요약(CellTraceSummary)을 같은 SaveChanges(=같은 트랜잭션)에서 갱신.
    /// 서비스마다 갱신 코드를 넣으면 빠뜨릴 수 있어 영속화 경계 한 곳에서 처리한다.
    /// </summary>
    private async Task ProjectCellTraceAsync(bool async, CancellationToken ct)
    {
        ChangeTracker.DetectChanges();
        var cells = ChangeTracker.Entries<Cell>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToDictionary(e => e.Entity.Id);
        foreach (var h in ChangeTracker.Entries<CellHistory>().Where(e => e.State == EntityState.Added))
            if (!cells.ContainsKey(h.Entity.CellId) && ChangeTracker.Entries<Cell>().FirstOrDefault(c => c.Entity.Id == h.Entity.CellId) is { } owner)
                cells[owner.Entity.Id] = owner;
        if (cells.Count == 0) return;

        var ids = cells.Keys.ToList();
        var q = CellTraceSummaries.Where(x => ids.Contains(x.CellId));
        var existing = (async ? await q.ToListAsync(ct) : q.ToList()).ToDictionary(x => x.CellId);
        foreach (var local in CellTraceSummaries.Local.Where(x => ids.Contains(x.CellId))) existing[local.CellId] = local;
        foreach (var (id, entry) in cells)
        {
            if (entry.State != EntityState.Added)
            {
                var nav = entry.Collection(c => c.History);
                if (!nav.IsLoaded)
                {
                    if (async) await nav.LoadAsync(ct);
                    else nav.Load();
                }
            }
            if (existing.TryGetValue(id, out var s))
            {
                Mes.Application.Tracking.CellTraceProjection.Apply(entry.Entity, entry.Entity.History, s);
                continue;
            }
            s = new CellTraceSummary();
            Mes.Application.Tracking.CellTraceProjection.Apply(entry.Entity, entry.Entity.History, s); // 키를 채운 뒤 Add
            CellTraceSummaries.Add(s);
            existing[id] = s;
        }
    }

    private bool IsSqlite => Database.ProviderName?.Contains("Sqlite", StringComparison.Ordinal) == true;

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        if (Database.ProviderName?.Contains("Sqlite", StringComparison.Ordinal) == true)
        {
            b.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
            b.Properties<DateTimeOffset?>().HaveConversion<UtcTicksConverter>();
        }
        b.Properties<string>().HaveMaxLength(200);
        // MSSQL time 형식은 24시간 미만만 저장(에이징 72h 사이클에서 실제 MSSQL 로 발견) → 모든 제공자에서 ticks(bigint)
        b.Properties<TimeSpan>().HaveConversion<long>();
        b.Properties<TimeSpan?>().HaveConversion<long>();
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Ignore<IDomainEvent>();
        ModelConfiguration.Apply(m, IsSqlite);
    }

    /// <summary>DateTimeOffset → UTC ticks(long). 정렬·비교가 SQL 에서 된다. 읽을 때는 UTC 오프셋.</summary>
    private sealed class UtcTicksConverter : ValueConverter<DateTimeOffset, long>
    {
        public UtcTicksConverter() : base(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero)) { }
    }
}
