using Mes.Application.Persistence;
using Mes.Application.Reporting;
using Microsoft.EntityFrameworkCore;

namespace Mes.Infrastructure.Persistence;

/// <summary>
/// MSSQL: 저장 프로시저 usp_BuildDailyProductionSummary 로 집계(마이그레이션 AddDailySummaryProcedure 에서 생성).
/// 업무 규칙은 도메인·LINQ 가 기준이고, SP 는 '대량 집합 연산'만 맡는다 — 결과가 LINQ 와 같은지 MsSql 테스트로 검증(ADR-009).
/// </summary>
public sealed class SqlServerDailySummaryBuilder : IDailySummaryBuilder
{
    private readonly MesDbContext _db;

    public SqlServerDailySummaryBuilder(MesDbContext db) => _db = db;

    public async Task<IReadOnlyList<DailyProductionSummary>> BuildAsync(DateOnly day, DateTimeOffset asOf, CancellationToken ct = default)
    {
        var d = day.ToDateTime(TimeOnly.MinValue);
        await _db.Database.ExecuteSqlInterpolatedAsync($"EXEC dbo.usp_BuildDailyProductionSummary @Day = {d}, @AsOf = {asOf}", ct);
        return await _db.DailyProductionSummaries.AsNoTracking().Where(x => x.Day == day).OrderBy(x => x.EquipmentId).ToListAsync(ct);
    }
}
