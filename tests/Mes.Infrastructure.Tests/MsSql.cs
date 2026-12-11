global using Mes.Application.Tests;
using Microsoft.Data.SqlClient;

namespace Mes.Infrastructure.Tests;

/// <summary>
/// MSSQL 통합 테스트: 환경변수 MES_MSSQL_CONNECTION 이 있을 때만 실행(없으면 Skip).
/// 필터: dotnet test --filter Category=MsSql. 연결 문자열·비밀번호는 커밋하지 않는다(CI 는 서비스 컨테이너 + 시크릿 없는 임시 값).
/// </summary>
public sealed class MsSqlFactAttribute : FactAttribute
{
    public MsSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(MsSql.BaseConnection))
            Skip = "MES_MSSQL_CONNECTION 이 없어 MSSQL 테스트를 건너뜀";
    }
}

public static class MsSql
{
    public static string? BaseConnection => Environment.GetEnvironmentVariable("MES_MSSQL_CONNECTION");

    /// <summary>테스트마다 고유 DB(병렬 실행·잔여 데이터 격리).</summary>
    public static string NewDatabase(string tag)
    {
        var b = new SqlConnectionStringBuilder(BaseConnection) { InitialCatalog = $"mes_t_{tag}_{Guid.NewGuid():N}"[..40] };
        return b.ConnectionString;
    }

    public static MesFixture NewFixture(string tag) => MesFixture.ForSqlServer(NewDatabase(tag));
}
