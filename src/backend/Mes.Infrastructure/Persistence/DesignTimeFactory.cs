using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Mes.Infrastructure.Persistence;

/// <summary>
/// dotnet ef 용(마이그레이션은 MSSQL 기준). 마이그레이션 '생성'에는 DB 연결이 필요 없다.
/// 적용(update)할 때만 MES_MSSQL_CONNECTION 환경변수를 쓴다(연결 문자열 커밋 금지).
/// </summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<MesDbContext>
{
    public MesDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("MES_MSSQL_CONNECTION") ?? "Server=localhost;Database=mes_design;Integrated Security=false;TrustServerCertificate=True";
        var o = new DbContextOptionsBuilder<MesDbContext>();
        DependencyInjection.ConfigureDb(o, DatabaseProvider.SqlServer, cs);
        return new MesDbContext(o.Options);
    }
}
