using Mes.Application.Persistence;
using Mes.Domain.Downtime;
using Mes.Domain.Inventory;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Quality;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Mes.Domain.WorkOrders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Mes.Infrastructure.Persistence;

/// <summary>
/// 테이블 매핑. 인덱스 설계 근거는 docs/DATABASE.md(23·24단계).
/// </summary>
internal static class ModelConfiguration
{
    public static void Apply(ModelBuilder m, bool sqlite)
    {
        m.Entity<Item>(e =>
        {
            e.ToTable("Item");
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(30);
        });

        m.Entity<Routing>(e =>
        {
            e.ToTable("Routing");
            e.HasKey(x => x.Code);
            e.OwnsMany(x => x.Steps, s => s.ToJson());
            e.OwnsMany(x => x.ReworkPaths, s => s.ToJson());
            e.Navigation(x => x.Steps).HasField("_steps");
        });

        m.Entity<Equipment>(e =>
        {
            e.ToTable("Equipment");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(30);
        });

        m.Entity<ReasonCode>(e =>
        {
            e.ToTable("ReasonCode");
            e.HasKey(x => x.Code);
            e.HasIndex(x => new { x.Category, x.GroupCode });
        });

        m.Entity<Recipe>(e =>
        {
            e.ToTable("Recipe");
            e.HasKey(x => x.Code);
            e.Ignore(x => x.DomainEvents);
            e.Ignore(x => x.ActiveVersion);
            e.Ignore(x => x.InProgressVersion);
            e.HasMany(x => x.Versions).WithOne().HasForeignKey(v => v.RecipeCode).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(x => x.Versions).HasField("_versions");
        });
        m.Entity<RecipeVersion>(e =>
        {
            e.ToTable("RecipeVersion");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.RecipeCode, x.Version }).IsUnique();
            e.OwnsMany(x => x.Parameters, p => p.ToJson());
            e.Navigation(x => x.Parameters).HasField("_parameters");
            e.Property(x => x.ChangeNote).HasMaxLength(500);
        });

        m.Entity<WorkOrder>(e =>
        {
            e.ToTable("WorkOrder");
            e.HasKey(x => x.No);
            e.Ignore(x => x.DomainEvents);
            e.Ignore(x => x.RemainingQty);
            e.HasIndex(x => x.ErpOrderNo);
            e.HasIndex(x => x.Status);
            RowVersion(e.Property(x => x.RowVersion), sqlite);
        });

        m.Entity<Cell>(e =>
        {
            e.ToTable("Cell");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(32);
            e.Ignore(x => x.DomainEvents);
            e.HasMany(x => x.History).WithOne().HasForeignKey(h => h.CellId).OnDelete(DeleteBehavior.Restrict);
            e.Navigation(x => x.History).HasField("_history");
            e.HasIndex(x => x.WorkOrderNo);
            e.HasIndex(x => new { x.Status, x.NextOperation });
        });
        m.Entity<CellHistory>(e =>
        {
            e.ToTable("CellHistory");
            e.HasKey(x => x.Id);
            e.Property(x => x.CellId).HasMaxLength(32);
            e.HasIndex(x => new { x.CellId, x.Seq }).IsUnique();                 // 역방향 추적
            e.HasIndex(x => new { x.EquipmentId, x.At }).IncludeProperties(x => new { x.CellId, x.Type, x.OperationCode }); // 정방향(설비·기간) — 24단계 실측으로 OperationCode 포함
            e.HasIndex(x => new { x.TrayId, x.At }).IncludeProperties(x => new { x.CellId, x.Type, x.OperationCode }); // 정방향(트레이) — 24단계: 키 조회 제거
            e.HasIndex(x => new { x.RecipeCode, x.RecipeVersion });              // 정방향(레시피 버전)
            e.Property(x => x.Detail).HasMaxLength(500);
        });

        m.Entity<Tray>(e =>
        {
            e.ToTable("Tray");
            e.HasKey(x => x.Id);
            e.Ignore(x => x.Current);
            e.Ignore(x => x.IsEmpty);
            e.HasMany(x => x.Loads).WithOne().HasForeignKey(l => l.TrayId);
            e.Navigation(x => x.Loads).HasField("_loads");
        });
        m.Entity<TrayLoad>(e =>
        {
            e.ToTable("TrayLoad");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TrayId, x.UnloadedAt });
            e.HasIndex(x => x.CellId);
        });

        m.Entity<GradingCriteria>(e =>
        {
            e.ToTable("GradingCriteria");
            e.HasKey(x => x.Version);
            e.OwnsMany(x => x.Bands, b => b.ToJson());
            e.Navigation(x => x.Bands).HasField("_bands");
            e.HasIndex(x => new { x.ItemCode, x.EffectiveFrom });
        });

        m.Entity<InventoryTransaction>(e =>
        {
            e.ToTable("InventoryTransaction");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.MovementKey);
            e.HasIndex(x => new { x.ItemCode, x.Location });
            e.HasIndex(x => x.At);
        });
        m.Entity<StockBalance>(e =>
        {
            e.ToTable("StockBalance");
            e.HasKey(x => new { x.ItemCode, x.Location });
            RowVersion(e.Property(x => x.RowVersion), sqlite);
        });

        m.Entity<DowntimeEvent>(e =>
        {
            e.ToTable("DowntimeEvent");
            e.HasKey(x => x.Id);
            e.Ignore(x => x.DomainEvents);
            e.Ignore(x => x.IsOpen);
            e.Ignore(x => x.HasReason);
            e.Ignore(x => x.NeedsReason);
            e.HasIndex(x => new { x.EquipmentId, x.StartedAt });
            e.HasIndex(x => new { x.ReasonCode, x.IsMicroStop });
            e.Property(x => x.Comment).HasMaxLength(500);
            RowVersion(e.Property(x => x.RowVersion), sqlite);
        });

        m.Entity<AlarmDefinition>(e =>
        {
            e.ToTable("AlarmDefinition");
            e.HasKey(x => x.Code);
        });
        m.Entity<Alarm>(e =>
        {
            e.ToTable("Alarm");
            e.HasKey(x => x.Id);
            e.Ignore(x => x.IsStanding);
            e.HasIndex(x => new { x.EquipmentId, x.Code, x.State });
            e.HasIndex(x => x.RaisedAt);
            e.Property(x => x.ActionNote).HasMaxLength(1000);
        });

        m.Entity<EquipmentStatus>(e =>
        {
            e.ToTable("EquipmentStatus");
            e.HasKey(x => x.EquipmentId);
            RowVersion(e.Property(x => x.RowVersion), sqlite);
        });

        m.Entity<AuditEntry>(e =>
        {
            e.ToTable("AuditLog");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.EntityType, x.EntityKey });
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.Actor);
            e.Property(x => x.BeforeJson).HasMaxLength(4000);
            e.Property(x => x.AfterJson).HasMaxLength(4000);
            e.Property(x => x.ChangedFields).HasMaxLength(500);
            e.Property(x => x.Reason).HasMaxLength(500);
        });

        m.Entity<OutboxMessage>(e =>
        {
            e.ToTable("OutboxMessage");
            e.HasKey(x => x.Seq); // 27단계: 생성 순서 = DB 순번(Guid 는 순서가 없다)
            e.HasIndex(x => x.Id).IsUnique();
            e.HasIndex(x => x.MessageKey).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.HasIndex(x => new { x.OrderingKey, x.Status, x.CreatedAt });
            e.Property(x => x.PayloadJson).HasMaxLength(8000);
            e.Property(x => x.LastError).HasMaxLength(2000);
        });

        m.Entity<ProcessedEquipmentEvent>(e =>
        {
            e.ToTable("ProcessedEquipmentEvent");
            e.HasKey(x => x.IdempotencyKey);
            e.HasIndex(x => x.ReceivedAt);
        });

        m.Entity<ProductionCountRecord>(e =>
        {
            e.ToTable("ProductionCount");
            e.HasKey(x => x.EventId);
            e.HasIndex(x => new { x.EquipmentId, x.At });
        });

        m.Entity<CellMeasurementSummary>(e =>
        {
            e.ToTable("CellMeasurement");
            e.HasKey(x => x.CellId);
        });
        m.Entity<MeasurementPoint>(e =>
        {
            e.ToTable("MeasurementPoint");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CellId, x.At });
        });

        m.Entity<CellTraceSummary>(e =>
        {
            e.ToTable("CellTraceSummary");
            e.HasKey(x => x.CellId);
            e.Property(x => x.CellId).HasMaxLength(32);
            // 대량 이력 리포트: 설비·기간별(등급 분포), 레시피 버전 리콜, 트레이 동료
            e.HasIndex(x => new { x.FormationEquipmentId, x.FormationStartedAt }).IncludeProperties(x => new { x.Grade, x.Status, x.RecipeVersion });
            e.HasIndex(x => new { x.RecipeCode, x.RecipeVersion, x.FormationStartedAt }).IncludeProperties(x => new { x.FormationEquipmentId }); // 24단계 실측: 키 조회 제거
            e.HasIndex(x => new { x.FormationTrayId, x.FormationStartedAt });
            e.HasIndex(x => x.WorkOrderNo).IncludeProperties(x => new { x.Grade, x.Status });
        });

        m.Entity<StockReconciliationLine>(e =>
        {
            e.ToTable("StockReconciliationLine");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.RunAt, x.Status });
        });

        m.Entity<IntegrationState>(e =>
        {
            e.ToTable("IntegrationState");
            e.HasKey(x => x.Key);
        });

        m.Entity<DailyProductionSummary>(e =>
        {
            e.ToTable("DailyProductionSummary");
            e.HasKey(x => new { x.Day, x.EquipmentId });
        });

        m.Entity<SpcCharacteristic>(e =>
        {
            e.ToTable("SpcCharacteristic");
            e.HasKey(x => x.Code);
        });
        m.Entity<SpcSample>(e =>
        {
            e.ToTable("SpcSample");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CharacteristicCode, x.Id });
        });
        m.Entity<HoldRecommendation>(e =>
        {
            e.ToTable("HoldRecommendation");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Status);
        });
        m.Entity<TerminalRelease>(e =>
        {
            e.ToTable("TerminalRelease");
            e.HasKey(x => x.Version);
            e.Property(x => x.Sha256).HasMaxLength(64);
            // 기존 행(마이그레이션)만 DB 기본값 100. 새 행은 0%도 그대로 저장되게 sentinel 을 -1 로(0 이 CLR 기본값이라 DB 기본값으로 바뀌는 EF 함정 방지)
            e.Property(x => x.RolloutPercent).HasDefaultValue(100).HasSentinel(-1);
        });
        m.Entity<TerminalProfile>(e =>
        {
            e.ToTable("TerminalProfile");
            e.HasKey(x => x.TerminalId);
            e.Property(x => x.TerminalId).HasMaxLength(64);
            e.Property(x => x.LineCode).HasMaxLength(16);
            e.Property(x => x.EquipmentId).HasMaxLength(32);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
        m.Entity<TerminalCheckIn>(e =>
        {
            e.ToTable("TerminalCheckIn");
            e.HasKey(x => x.TerminalId);
            e.Property(x => x.TerminalId).HasMaxLength(64);
            e.Property(x => x.Version).HasMaxLength(32);
            e.Property(x => x.Decision).HasMaxLength(16);
            e.HasIndex(x => x.LastSeenAt);
        });
    }

    private static void RowVersion(PropertyBuilder<byte[]?> p, bool sqlite)
    {
        if (sqlite) p.IsConcurrencyToken(false).ValueGeneratedNever();
        else p.IsRowVersion();
    }
}
