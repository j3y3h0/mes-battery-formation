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
using Mes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Mes.Infrastructure;

public enum DatabaseProvider
{
    Sqlite,
    SqlServer,
}

public static class DependencyInjection
{
    public static void ConfigureDb(DbContextOptionsBuilder o, DatabaseProvider provider, string connectionString)
    {
        if (provider == DatabaseProvider.SqlServer)
            o.UseSqlServer(connectionString, s => s.MigrationsAssembly(typeof(MesDbContext).Assembly.FullName).EnableRetryOnFailure(3));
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
        s.AddDbContext<MesDbContext>(o => ConfigureDb(o, provider, connectionString));
        s.AddScoped<IMesDbContext>(sp => sp.GetRequiredService<MesDbContext>());
        s.AddSingleton<IIdGenerator, GuidIdGenerator>();
        s.AddScoped<MasterDataService>();
        s.AddScoped<WorkOrderService>();
        s.AddScoped<InventoryService>();
        s.AddScoped<SpcService>();
        s.AddScoped<TrackingService>();
        s.AddScoped<EquipmentEventService>();
        s.AddScoped<DowntimeService>();
        s.AddScoped<AlarmService>();
        s.AddScoped<OeeService>();
        s.AddScoped<AuditQueryService>();
        return s;
    }
}
