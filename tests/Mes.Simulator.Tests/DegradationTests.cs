using Mes.Domain.Maintenance;
using Mes.Equipment.Simulator.Model;

namespace Mes.Simulator.Tests;

/// <summary>TODO B-4: 고장 전조 주입(시드 재현)과 탐지 방법 비교 실험.</summary>
public class DegradationTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 같은_시드면_같은_시나리오이고_설비를_빼도_다른_설비의_고장은_그대로()
    {
        var s = new DegradationScenario { Seed = 7, Days = 60 };
        var a = DegradationSimulator.Generate(s, Start);
        var b = DegradationSimulator.Generate(s, Start);
        Assert.Equal(a.Failures, b.Failures);
        Assert.Equal(a.Samples.Take(50), b.Samples.Take(50));
        var only1 = DegradationSimulator.Generate(s with { Equipment = ["CHG-01"] }, Start);
        Assert.Equal(a.Failures.Where(f => f.EquipmentId == "CHG-01"), only1.Failures);
        Assert.NotEqual(a.Failures, DegradationSimulator.Generate(s with { Seed = 8 }, Start).Failures);
        Assert.DoesNotContain(a.Failures, f => f.At < Start.AddDays(s.BaselineDays)); // 정상 기준 구간에는 고장 없음
        Assert.All(a.Samples, x => Assert.Equal(0, (x.At - Start).TotalHours % s.SampleHours));
    }

    [Fact]
    public void 전조는_고장_직전까지_해당_신호만_선형으로_올리고_수리_중에는_샘플이_없다()
    {
        var s = new DegradationScenario { Seed = 3, Days = 365, Equipment = ["CHG-01"] };
        var run = DegradationSimulator.Generate(s, Start);
        double Mean(IEnumerable<double> v) => v.Average();
        HealthSample Last(FailureRecord f) => run.Samples.Last(x => x.At < f.At);
        var temp = run.Failures.Where(f => f.Pattern == PrecursorPattern.Temperature).ToList();
        var res = run.Failures.Where(f => f.Pattern == PrecursorPattern.ContactResistance).ToList();
        Assert.NotEmpty(temp);
        Assert.NotEmpty(res);
        // 고장 직전 온도는 정상보다 약 4σ(2 °C) 높고, 저항 전조 때 온도는 정상 근처
        Assert.InRange(Mean(temp.Select(f => Last(f).TemperatureRiseC)) - s.TempMean, 1.2, 2.8);
        Assert.InRange(Mean(res.Select(f => Last(f).ContactResistanceMilliOhm)) - s.ResistanceMean, 0.3, 0.7);
        Assert.InRange(Mean(res.Select(f => Last(f).TemperatureRiseC)) - s.TempMean, -0.6, 0.6);
        Assert.All(run.Failures.Where(f => f.Pattern == PrecursorPattern.Sudden), f => Assert.Null(f.PrecursorStart));
        Assert.All(run.Failures.Where(f => f.Pattern != PrecursorPattern.Sudden), f => Assert.InRange((f.At - f.PrecursorStart!.Value).TotalHours, 4, 100));
        var f0 = run.Failures[0];
        Assert.DoesNotContain(run.Samples, x => x.At >= f0.At && x.At < f0.At.AddHours(s.RepairHours));
    }

    [Fact]
    public void 비교_실험은_결정적이고_같은_오경보율이면_단일_값보다_EWMA_가_더_많이_잡는다()
    {
        var runs = new[] { 1, 2, 3 }.Select(sd => DegradationSimulator.Generate(new DegradationScenario { Seed = sd, Days = 120 }, Start)).ToList();
        var a = PredictiveExperiment.Compare(runs);
        Assert.Equal(a, PredictiveExperiment.Compare(runs), new ResultComparer());
        Assert.All(a, r =>
        {
            Assert.True(r.Detected <= r.WithPrecursor);
            Assert.Equal(r.Failures, r.WithPrecursor + r.Sudden);
            Assert.True(r.FalseAdvices <= r.Advices);
            Assert.True(r.MaxAdvicesIn10Min <= 4); // 설비 4대 × 묶음 24 h → 홍수 없음
        });

        var cal = new[] { 101, 102 }.Select(sd => new DegradationScenario { Seed = sd, Days = 120 }).ToList();
        var shewhart = PredictiveExperiment.Calibrate(new DetectorSettings(DetectorKind.Shewhart), cal, Start, 0.5);
        var ewma = PredictiveExperiment.Calibrate(new DetectorSettings(DetectorKind.Ewma), cal, Start, 0.5);
        Assert.True(shewhart.L > 3); // 3σ 는 정상 운전에서 설비·월 0.5 건보다 자주 울림
        var fair = PredictiveExperiment.Compare(runs, [shewhart, ewma]);
        Assert.True(fair[1].DetectionRate > fair[0].DetectionRate, $"EWMA {fair[1].DetectionRate} ≤ 단일 값 {fair[0].DetectionRate}");
        var md = PredictiveExperiment.ToMarkdown(fair, runs[0].Scenario, [1, 2, 3]);
        Assert.Contains("시뮬레이션 결과", md, StringComparison.Ordinal);
        Assert.Contains("| EWMA(λ 0.2, L ", md, StringComparison.Ordinal);
    }

    private sealed class ResultComparer : IEqualityComparer<PdmMethodResult>
    {
        public bool Equals(PdmMethodResult? x, PdmMethodResult? y) =>
            x is not null && y is not null && x.Method == y.Method && x.Detected == y.Detected && x.Advices == y.Advices && x.MedianLeadHours == y.MedianLeadHours;
        public int GetHashCode(PdmMethodResult obj) => obj.Method.GetHashCode(StringComparison.Ordinal);
    }
}
