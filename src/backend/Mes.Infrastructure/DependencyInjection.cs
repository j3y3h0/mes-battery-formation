using Mes.Application.Abstractions;
using Mes.Application.Audit;
using Mes.Application.Inventory;
using Mes.Application.MasterData;
using Mes.Application.Monitoring;
using Mes.Application.Performance;
using Mes.Application.Measurements;
using Mes.Application.Quality;
using Mes.Application.Reporting;
using Mes.Application.Shopfloor;
using Mes.Application.Tracking;
using Mes.Application.WorkOrders;
using Mes.Infrastructure.Measurements;
using Mes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Mes.Infrastructure;

public enum DatabaseProvider
{
    Sqlite,
    SqlServer,
    InMemory,
}

public static class DependencyInjection
{
    public static void ConfigureDb(DbContextOptionsBuilder o, DatabaseProvider provider, string connectionString)
    {
        if (provider == DatabaseProvider.SqlServer)
            o.UseSqlServer(connectionString, s => s.MigrationsAssembly(typeof(MesDbContext).Assembly.FullName).EnableRetryOnFailure(3));
        else if (provider == DatabaseProvider.InMemory)
            o.UseInMemoryDatabase("formation-demo", new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot());
        else
            o.UseSqlite(connectionString);
        o.ReplaceService<IModelCacheKeyFactory, ProviderModelCacheKeyFactory>();
    }

    /// <summary>이미 열린 SQLite 연결(in-memory 테스트·데모)용.</summary>
    public static void ConfigureSqlite(DbContextOptionsBuilder o, System.Data.Common.DbConnection connection)
    {
        o.UseSqlite(connection);
        o.ReplaceService<IModelCacheKeyFactory, ProviderModelCacheKeyFactory>();
    }

    /// <summary>MES 애플리케이션 서비스 + DbContext 등록. 연결 문자열은 설정/환경변수에서만 받는다(커밋 금지).</summary>
    public static IServiceCollection AddMesCore(this IServiceCollection s, DatabaseProvider provider, string connectionString)
    {
        // 옵션은 싱글턴: 백그라운드 작업(아웃박스 디스패처 등)이 요청 범위 밖에서 '작업 단위마다 새 DbContext' 를 만들 수 있게
        s.AddDbContext<MesDbContext>(o => ConfigureDb(o, provider, connectionString), optionsLifetime: ServiceLifetime.Singleton);
        s.AddScoped<IMesDbContext>(sp => sp.GetRequiredService<MesDbContext>());
        s.AddSingleton<Func<IMesDbContext>>(sp => () => new MesDbContext(sp.GetRequiredService<DbContextOptions<MesDbContext>>()));
        s.AddSingleton<Func<MesDbContext>>(sp => () => new MesDbContext(sp.GetRequiredService<DbContextOptions<MesDbContext>>()));
        s.AddSingleton<IIdGenerator, GuidIdGenerator>();
        s.AddScoped<MasterDataService>();
        s.AddScoped<WorkOrderService>();
        s.AddScoped<InventoryService>();
        s.AddScoped<ShipmentService>();
        s.AddScoped<SpcService>();
        s.AddScoped<TrackingService>();
        s.AddScoped<EquipmentEventService>();
        s.AddScoped<DowntimeService>();
        s.AddScoped<AlarmService>();
        s.AddScoped<OeeService>();
        // APS 제안(B-2): 계획기는 호스트가 꽂는다(API = CP-SAT). 없으면 규칙 기반
        s.AddScoped(sp => new Mes.Application.Planning.ApsService(sp.GetRequiredService<IMesDbContext>(), sp.GetRequiredService<Mes.Domain.Common.IClock>(),
            sp.GetRequiredService<ICurrentUser>(), sp.GetService<Mes.Domain.Planning.IApsPlanner>()));
        s.AddScoped<Mes.Application.Monitoring.CollectorHeartbeatService>(); // 수집기 하트비트(report §5-4)
        s.AddScoped<Mes.Application.Maintenance.PredictiveMaintenanceService>(); // 예지보전 정비 권고(B-4) — 조회 전용
        s.AddScoped<AuditQueryService>();
        s.AddScoped<Mes.Application.Integration.OutboxAdminService>();
        s.AddScoped<Mes.Application.Integration.StockReconciliationService>();
        s.AddScoped<Mes.Application.Shopfloor.DashboardService>();
        s.AddScoped<Mes.Application.Shopfloor.TwinService>();
        s.AddScoped<Mes.Application.Shopfloor.StationService>();
        s.AddScoped<Mes.Application.Terminals.TerminalService>();
        s.AddScoped<OpsMetricsService>();
        s.AddScoped<Mes.Application.Insights.IInsightProvider>(sp => new Mes.Application.Insights.RuleBasedInsightProvider(
            sp.GetRequiredService<IMesDbContext>(), sp.GetRequiredService<Mes.Domain.Common.IClock>(), sp.GetService<Mes.Application.Insights.InsightOptions>()));
        if (provider == DatabaseProvider.SqlServer)
        {
            // MSSQL: 집합 집계는 SP, 측정 원본은 SqlBulkCopy(22·23단계 실측 근거, ADR-009).
            s.AddScoped<IDailySummaryBuilder, SqlServerDailySummaryBuilder>();
            s.AddScoped<IMeasurementWriter, SqlBulkMeasurementWriter>();
        }
        else
        {
            s.AddScoped<IDailySummaryBuilder, LinqDailySummaryBuilder>();
            s.AddScoped<IMeasurementWriter, EfMeasurementWriter>();
        }
        s.AddScoped<MeasurementIngestService>();
        return s;
    }
}
