using System.Globalization;
using Mes.Application.Abstractions;
using Mes.Application.Insights;
using Mes.Domain.Common;
using Mes.Domain.Maintenance;
using Mes.Domain.MasterData;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Maintenance;

public sealed record PdmSignalStatus(string Signal, double Mean, double Sigma);

public sealed record PdmEquipmentDto(string EquipmentId, int Buckets, IReadOnlyList<PdmSignalStatus> Baseline, string? Note);

/// <summary>정비 권고 1건(알람 아님). Sentence 는 근거 붙은 문장 — 숫자는 모두 근거에 있다(InsightGuard).</summary>
public sealed record PdmAdviceDto(string EquipmentId, DateTimeOffset At, string Method, IReadOnlyList<string> Signals, double Statistic, double Limit, InsightSentence Sentence);

public sealed record PdmReportDto(DateTimeOffset From, DateTimeOffset To, DateTimeOffset BaselineUntil, string Method,
    IReadOnlyList<PdmEquipmentDto> Equipment, IReadOnlyList<PdmAdviceDto> Advices, IReadOnlyList<string> Assumptions);

/// <summary>
/// 예지보전 정비 권고(TODO B-4). MES 에 이미 있는 데이터로 충방전기마다 4시간 묶음 신호 두 개를 만든다:
/// 화성 최고 온도 평균(셀 측정 요약, 화성 종료 시각 기준)과 순간정지 수(비가동 이벤트).
/// 구간 앞 7일을 정상 기준(Phase I)으로 잡고 EWMA 로 위쪽 이동을 본다 — 한계 L 은 시뮬레이션에서 단일 값 규칙과 같은 오경보율로 맞춘 값(docs/PREDICTIVE.md).
/// **알람을 만들지 않는다**: 알람 표·등급·중복 억제·현장 경보음과 별개인 조회 결과이고, 저장도 하지 않는다(조회할 때마다 다시 계산 — 결정적).
/// </summary>
public sealed class PredictiveMaintenanceService(IMesDbContext db, IClock clock)
{
    public const int BucketHours = 4;
    public static readonly TimeSpan BaselinePeriod = TimeSpan.FromDays(7);
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);
    /// <summary>비가동이 이 시간 이상이면 수리·점검이 있었다고 보고 탐지기를 처음부터(정비 완료).</summary>
    public static readonly TimeSpan RepairThreshold = TimeSpan.FromMinutes(30);
    public static readonly DetectorSettings Method = new(DetectorKind.Ewma, Lambda: 0.2, L: 3.45);
    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);
    private static readonly string[] Signals = ["화성 최고 온도", "순간정지"];

    public async Task<PdmReportDto> AdviseAsync(DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default)
    {
        var t = to ?? clock.UtcNow;
        var f = from ?? t - TimeSpan.FromDays(14);
        if (t <= f) throw new DomainException("pdm_range", "구간의 끝이 시작보다 늦어야 합니다.");
        if (t - f > MaxRange) throw new DomainException("pdm_range", $"구간은 최대 {MaxRange.TotalDays:0}일입니다.");
        var baselineUntil = f + BaselinePeriod;
        if (t - baselineUntil < TimeSpan.FromHours(BucketHours))
            throw new DomainException("pdm_range", $"앞 {BaselinePeriod.TotalDays:0}일은 정상 기준이라 구간이 그보다 길어야 합니다.");

        var chargers = await db.Equipment.AsNoTracking().Where(e => e.Type == EquipmentType.Charger).OrderBy(e => e.Id).Select(e => e.Id).ToListAsync(ct);
        var temps = await (from c in db.CellTraceSummaries.AsNoTracking()
                           join m in db.CellMeasurements.AsNoTracking() on c.CellId equals m.CellId
                           where c.FormationEquipmentId != null && m.MaxTemperatureC != null && m.FormationEndAt != null && m.FormationEndAt >= f && m.FormationEndAt < t
                           select new { Eq = c.FormationEquipmentId!, At = m.FormationEndAt!.Value, Temp = (double)m.MaxTemperatureC!.Value }).ToListAsync(ct);
        var downs = await db.DowntimeEvents.AsNoTracking().Where(d => d.StartedAt >= f && d.StartedAt < t)
            .Select(d => new { d.EquipmentId, d.StartedAt, d.EndedAt, d.IsMicroStop }).ToListAsync(ct);

        long Bucket(DateTimeOffset at) => (long)Math.Floor((at - f).TotalHours / BucketHours);
        var equipment = new List<PdmEquipmentDto>();
        var advices = new List<PdmAdviceDto>();
        foreach (var eq in chargers)
        {
            var tb = temps.Where(x => x.Eq == eq).GroupBy(x => Bucket(x.At)).ToDictionary(g => g.Key, g => g.Average(x => x.Temp));
            var mb = downs.Where(x => x.EquipmentId == eq && x.IsMicroStop).GroupBy(x => Bucket(x.StartedAt)).ToDictionary(g => g.Key, g => g.Count());
            var repairs = downs.Where(x => x.EquipmentId == eq && !x.IsMicroStop && x.EndedAt is { } e && e - x.StartedAt >= RepairThreshold)
                .Select(x => x.EndedAt!.Value).Order().ToList();
            var buckets = tb.Keys.Order().Select(b => (b, At: f.AddHours((b + 1) * BucketHours), Temp: tb[b], Micro: mb.GetValueOrDefault(b))).ToList();
            var normal = buckets.Where(x => x.At <= baselineUntil).ToList();
            SignalBaseline temp;
            try
            {
                temp = SignalBaseline.Estimate(Signals[0], normal.Select(x => x.Temp).ToList());
            }
            catch (DomainException e)
            {
                equipment.Add(new PdmEquipmentDto(eq, buckets.Count, [], "정상 기준 부족: " + e.Message));
                continue;
            }
            // 순간정지 수는 0 이 대부분인 셈값이라 표본 σ 가 0 이 되기 쉽다 → 포아송 σ = √평균(최소 0.5)로 하한
            var mm = normal.Count == 0 ? 0 : normal.Average(x => (double)x.Micro);
            var msd = normal.Count < 2 ? 0 : Math.Sqrt(normal.Sum(x => (x.Micro - mm) * (x.Micro - mm)) / (normal.Count - 1));
            var micro = new SignalBaseline(Signals[1], mm, Math.Max(msd, Math.Sqrt(Math.Max(mm, 0.25))));
            equipment.Add(new PdmEquipmentDto(eq, buckets.Count, [new(temp.Signal, temp.Mean, temp.Sigma), new(micro.Signal, micro.Mean, micro.Sigma)], null));

            var advisor = new MaintenanceAdvisor(Method, [temp, micro], TimeSpan.FromHours(24));
            var ri = 0;
            foreach (var x in buckets.Where(x => x.At > baselineUntil))
            {
                while (ri < repairs.Count && repairs[ri] <= x.At) { advisor.MaintenanceDone(eq); ri++; }
                if (advisor.Feed(eq, x.At, [x.Temp, x.Micro]) is { } a) advices.Add(ToDto(a, temp, micro));
            }
        }
        return new PdmReportDto(f, t, baselineUntil, Method.Label, equipment, advices.OrderBy(a => a.At).ThenBy(a => a.EquipmentId, StringComparer.Ordinal).ToList(),
        [
            $"신호 = {BucketHours} h 묶음: 화성 최고 온도 평균(셀 측정 요약), 순간정지 수(비가동). 접촉 저항은 MES 에 수집하지 않아 제외",
            $"정상 기준 = 구간 앞 {BaselinePeriod.TotalDays:0}일, 탐지 = {Method.Label}(한계는 시뮬레이션 보정값 — 가정)",
            $"{RepairThreshold.TotalMinutes:0} min 이상 비가동이 끝나면 정비 완료로 보고 탐지기 초기화, 같은 설비 권고는 24 h 안에 한 번",
            "정비 권고는 알람이 아니다: 알람 표·등급·경보음과 별개, 저장하지 않음, 점검 여부는 보전 담당이 판단",
        ]);
    }

    private static PdmAdviceDto ToDto(MaintenanceAdvice a, SignalBaseline temp, SignalBaseline micro)
    {
        var c = CultureInfo.InvariantCulture;
        var at = a.At.ToOffset(Kst).ToString("yyyy-MM-dd HH:mm", c);
        var stat = a.Statistic.ToString("0.00", c);
        var limit = a.Limit.ToString("0.00", c);
        var signals = string.Join("·", a.Signals);
        var text = $"{a.EquipmentId}: {signals} 이(가) 정상 기준보다 올라감({at} KST, EWMA {stat} > 한계 {limit}). 다음 계획정지·교대 사이 점검 권고 — 알람 아님.";
        var tm = temp.Mean.ToString("0.0", c);
        var mm = micro.Mean.ToString("0.00", c);
        return new PdmAdviceDto(a.EquipmentId, a.At, a.Method, a.Signals, a.Statistic, a.Limit, new InsightSentence("maintenance-advice", text,
        [
            new("설비", a.EquipmentId), new("신호", signals), new("시각(KST)", at), new("EWMA(표준화)", stat), new("한계", limit),
            new("정상 온도 평균(°C)", tm), new($"정상 순간정지 평균(건/{BucketHours} h)", mm),
        ]));
    }
}
