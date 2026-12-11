using Mes.Domain.Downtime;
using Mes.Domain.Inventory;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Quality;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Mes.Domain.WorkOrders;
using Mes.Application.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Abstractions;

/// <summary>
/// 애플리케이션이 보는 영속화 경계. Repository 계층을 따로 두지 않고 DbSet 을 직접 쓴다(ADR-008).
/// 구현: Mes.Infrastructure.MesDbContext (MSSQL 운영 / SQLite 테스트).
/// </summary>
public interface IMesDbContext : IAsyncDisposable
{
    DbSet<Item> Items { get; }
    DbSet<Routing> Routings { get; }
    DbSet<Equipment> Equipment { get; }
    DbSet<ReasonCode> ReasonCodes { get; }
    DbSet<Recipe> Recipes { get; }
    DbSet<WorkOrder> WorkOrders { get; }
    DbSet<Cell> Cells { get; }
    DbSet<CellHistory> CellHistory { get; }
    DbSet<Tray> Trays { get; }
    DbSet<TrayLoad> TrayLoads { get; }
    DbSet<GradingCriteria> GradingCriteria { get; }
    DbSet<InventoryTransaction> InventoryTransactions { get; }
    DbSet<StockBalance> StockBalances { get; }
    DbSet<DowntimeEvent> DowntimeEvents { get; }
    DbSet<AlarmDefinition> AlarmDefinitions { get; }
    DbSet<Alarm> Alarms { get; }
    DbSet<EquipmentStatus> EquipmentStatuses { get; }
    DbSet<AuditEntry> AuditEntries { get; }
    DbSet<OutboxMessage> OutboxMessages { get; }
    DbSet<ProcessedEquipmentEvent> ProcessedEquipmentEvents { get; }
    DbSet<ProductionCountRecord> ProductionCounts { get; }
    DbSet<CellMeasurementSummary> CellMeasurements { get; }
    DbSet<MeasurementPoint> MeasurementPoints { get; }
    DbSet<DailyProductionSummary> DailyProductionSummaries { get; }
    DbSet<CellTraceSummary> CellTraceSummaries { get; }
    DbSet<IntegrationState> IntegrationStates { get; }
    DbSet<StockReconciliationLine> StockReconciliationLines { get; }
    DbSet<SpcCharacteristic> SpcCharacteristics { get; }
    DbSet<SpcSample> SpcSamples { get; }
    DbSet<HoldRecommendation> HoldRecommendations { get; }
    DbSet<TerminalRelease> TerminalReleases { get; }
    DbSet<TerminalProfile> TerminalProfiles { get; }
    DbSet<TerminalCheckIn> TerminalCheckIns { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>현재 사용자(API: JWT 클레임, 수집기: system).</summary>
public interface ICurrentUser
{
    Mes.Domain.Security.UserContext User { get; }
}

public sealed class FixedCurrentUser : ICurrentUser
{
    public FixedCurrentUser(Mes.Domain.Security.UserContext user) => User = user;
    public Mes.Domain.Security.UserContext User { get; set; }
}

/// <summary>ID 생성 추상화(테스트에서 결정적 ID).</summary>
public interface IIdGenerator
{
    Guid NewId();
}

/// <summary>실시간 알림(SignalR). 저장 성공 후에만 호출한다.</summary>
public interface IRealtimeNotifier
{
    Task EquipmentStatusChanged(string equipmentId, string state, DateTimeOffset since, CancellationToken ct = default);
    Task AlarmRaised(Guid alarmId, string equipmentId, string code, string severity, string description, DateTimeOffset at, CancellationToken ct = default);
    Task ProductionUpdated(string equipmentId, int total, int good, DateTimeOffset at, CancellationToken ct = default);
    Task DowntimeReasonRequested(Guid downtimeId, string equipmentId, DateTimeOffset dueAt, CancellationToken ct = default);
}

public sealed class NullRealtimeNotifier : IRealtimeNotifier
{
    public static readonly NullRealtimeNotifier Instance = new();
    public Task EquipmentStatusChanged(string equipmentId, string state, DateTimeOffset since, CancellationToken ct = default) => Task.CompletedTask;
    public Task AlarmRaised(Guid alarmId, string equipmentId, string code, string severity, string description, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
    public Task ProductionUpdated(string equipmentId, int total, int good, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
    public Task DowntimeReasonRequested(Guid downtimeId, string equipmentId, DateTimeOffset dueAt, CancellationToken ct = default) => Task.CompletedTask;
}
