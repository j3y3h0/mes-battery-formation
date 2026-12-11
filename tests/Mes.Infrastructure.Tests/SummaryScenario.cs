using Mes.Application.Persistence;
using Mes.Domain.Downtime;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Mes.Infrastructure.Tests;

/// <summary>
/// 일별 요약 경계 사례 데이터(SP ≡ LINQ 비교용). 생산일 = KST 08:00(=23:00 UTC 전날) 시작.
///  - 생산 카운트는 사이클(트레이) 단위: Total=1, Good=0/1 (OEE 입력과 같은 의미)
///  - 창 경계 정확히 위/직전의 생산 카운트
///  - 창을 가로지르는 비가동(앞·뒤로 잘림), 열린 비가동(asOf 까지), 사유 있음/없음, 순간정지
/// </summary>
public static class SummaryScenario
{
    public static readonly DateOnly Day = new(2026, 12, 2);
    public static DateTimeOffset Ws => new(2026, 12, 1, 23, 0, 0, TimeSpan.Zero);
    public static DateTimeOffset AsOf => Ws.AddHours(20).AddMinutes(17).AddSeconds(31);

    public static async Task InsertAsync(MesDbContext db)
    {
        var n = 0;
        void Count(string eq, DateTimeOffset at, int total, int good) =>
            db.ProductionCounts.Add(new ProductionCountRecord { EventId = $"S{++n}", EquipmentId = eq, At = at, Total = total, Good = good });

        Count("CHG-01", Ws, 1, 1);                           // 경계 시작 = 포함
        Count("CHG-01", Ws.AddHours(7), 1, 1);
        Count("CHG-01", Ws.AddDays(1).AddTicks(-10), 1, 0); // 끝 직전 = 포함
        Count("CHG-01", Ws.AddDays(1), 1, 1);              // 다음 날
        Count("CHG-02", Ws.AddMinutes(-1), 1, 1);          // 전날
        Count("CHG-02", Ws.AddHours(3), 1, 0);
        Count("OCV-01", Ws.AddHours(5), 1, 1);

        var pol = DowntimePolicy.Default;
        var reasons = await db.ReasonCodes.ToDictionaryAsync(r => r.Code);
        var i = 0;
        DowntimeEvent Down(string eq, DateTimeOffset start, TimeSpan? len, string? reason)
        {
            var d = new DowntimeEvent(new Guid(++i, 0, 0, new byte[8]), eq, EquipmentState.Alarm, start, pol);
            if (reason is not null) d.RecordReason(reasons[reason], "op.park", start.AddMinutes(1));
            if (len is { } l) d.Close(start + l, pol);
            db.DowntimeEvents.Add(d);
            return d;
        }

        Down("CHG-01", Ws.AddMinutes(-30), TimeSpan.FromMinutes(45), "DT-EQ-01");           // 앞에서 잘림 → 15분
        Down("CHG-01", Ws.AddHours(2), TimeSpan.FromSeconds(90.7), null);                  // 순간정지, 소수 초 절사
        Down("CHG-01", Ws.AddHours(23).AddMinutes(50), TimeSpan.FromMinutes(40), null);    // 뒤에서 잘림 → 10분
        Down("CHG-02", Ws.AddHours(4), TimeSpan.FromHours(1), "DT-PM-01");
        Down("CHG-02", Ws.AddHours(19), null, null);                                       // 열린 비가동 → asOf 까지
        Down("CHG-03", Ws.AddHours(-5), TimeSpan.FromHours(1), "DT-EQ-02");                // 전날 = 제외
        Down("CHG-04", Ws.AddHours(-2), TimeSpan.FromDays(2), "DT-EQ-03");                 // 하루 전체 덮음
        Down("AGR-01", Ws.AddHours(21), null, null);                                       // asOf 이후 시작한 열린 건 → 0초, 건수 1
        await db.SaveChangesAsync();
    }

    public static string Format(IEnumerable<DailyProductionSummary> rows) =>
        string.Join("\n", rows.OrderBy(r => r.EquipmentId, StringComparer.Ordinal)
            .Select(r => $"{r.Day:yyyy-MM-dd} {r.EquipmentId} c={r.Cycles} g={r.GoodCycles} dn={r.DowntimeEvents} ds={r.DowntimeSeconds} nr={r.NoReasonDowntimeSeconds}"));
}
