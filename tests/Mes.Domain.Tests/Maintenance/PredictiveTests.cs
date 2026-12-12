using Mes.Domain.Common;
using Mes.Domain.Maintenance;

namespace Mes.Domain.Tests.Maintenance;

/// <summary>TODO B-4: 예지보전 탐지기(단일 값·EWMA·CUSUM·MEWMA)와 정비 권고 중복 억제.</summary>
public class PredictiveTests
{
    private static int FirstSignal(DetectorSettings s, int signals, double[] z, int max = 100)
    {
        var d = new ShiftDetector(s, signals);
        for (var t = 1; t <= max; t++)
            if (d.Update(z).Count > 0) return t;
        return -1;
    }

    [Fact]
    public void 단일_값은_3σ_를_넘는_순간만_본다()
    {
        Assert.Equal(1, FirstSignal(new(DetectorKind.Shewhart), 1, [3.1]));
        Assert.Equal(-1, FirstSignal(new(DetectorKind.Shewhart), 1, [2.9]));
    }

    [Fact]
    public void EWMA_는_시간에_따라_넓어지는_한계로_지속_이동을_잡는다()
    {
        // λ 0.2, L 3: 1.5σ 이동은 5번째(z 1.00848 > 3σ_z 0.94479), 1σ 이동은 정상 상태 한계(1.0)에 닿지 않는다(손 계산·파이썬 확인)
        Assert.Equal(5, FirstSignal(new(DetectorKind.Ewma), 1, [1.5]));
        Assert.Equal(-1, FirstSignal(new(DetectorKind.Ewma), 1, [1.0]));
    }

    [Fact]
    public void CUSUM_은_k_를_넘는_만큼_쌓아_h_를_넘으면_신호()
    {
        // 1σ 이동, k 0.5 → 한 번에 0.5 씩 → 11번째에 5.5 > 5
        Assert.Equal(11, FirstSignal(new(DetectorKind.Cusum), 1, [1.0]));
        Assert.Equal(-1, FirstSignal(new(DetectorKind.Cusum), 1, [0.5]));
    }

    [Fact]
    public void MEWMA_는_신호_셋이_1σ_씩_함께_오르면_단변량이_놓치는_것을_잡는다()
    {
        double[] all = [1.0, 1.0, 1.0];
        Assert.Equal(7, FirstSignal(new(DetectorKind.Mewma), 3, all)); // T² 17.64 > 16.27
        Assert.Equal(-1, FirstSignal(new(DetectorKind.Ewma), 3, all));
        var d = new ShiftDetector(new(DetectorKind.Mewma), 3);
        IReadOnlyList<int> hit = [];
        for (var t = 0; t < 7; t++) hit = d.Update([1.0, 1.0, -0.2]);
        Assert.DoesNotContain(2, hit); // 아래로 간 신호는 원인으로 적지 않음
    }

    [Fact]
    public void 기준은_정상_구간에서_추정하고_부족하면_거부한다()
    {
        var b = SignalBaseline.Estimate("온도", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        Assert.Equal(5.5, b.Mean, 10);
        Assert.Equal(3.0276503540974917, b.Sigma, 10);
        Assert.Equal(1.0, b.Z(5.5 + b.Sigma), 10);
        Assert.Equal("pdm_baseline", Assert.Throws<DomainException>(() => SignalBaseline.Estimate("x", [1, 2, 3])).Code);
        Assert.Equal("pdm_baseline", Assert.Throws<DomainException>(() => SignalBaseline.Estimate("x", Enumerable.Repeat(1.0, 12).ToList())).Code);
        Assert.Equal("pdm_lambda", Assert.Throws<DomainException>(() => new ShiftDetector(new(DetectorKind.Ewma, Lambda: 0), 1)).Code);
        Assert.Equal("pdm_signals", Assert.Throws<DomainException>(() => new ShiftDetector(new(DetectorKind.Ewma), 1).Update([1, 2])).Code);
    }

    [Fact]
    public void 권고는_설비당_열린_것이_있으면_합치고_정비_뒤에는_다시_낸다()
    {
        var a = new MaintenanceAdvisor(new(DetectorKind.Shewhart), [new("온도", 0, 1), new("저항", 0, 1)], TimeSpan.FromHours(24));
        var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var first = a.Feed("CHG-01", t0, [4, 0]);
        Assert.NotNull(first);
        Assert.Equal(["온도"], first!.Signals);
        Assert.Equal("단일 값 3σ", first.Method);
        Assert.Null(a.Feed("CHG-01", t0.AddHours(1), [4, 4]));      // 열린 권고에 합침
        Assert.NotNull(a.Feed("CHG-02", t0.AddHours(1), [0, 4]));   // 다른 설비는 따로
        Assert.Null(a.Feed("CHG-01", t0.AddHours(2), [0, 0]));
        a.MaintenanceDone("CHG-01");
        Assert.NotNull(a.Feed("CHG-01", t0.AddHours(3), [0, 5]));   // 정비 뒤 새 권고
        Assert.NotNull(a.Feed("CHG-01", t0.AddHours(28), [5, 0]));  // 24 h 지나면 새 권고
        Assert.Equal("pdm_signals", Assert.Throws<DomainException>(() => a.Feed("CHG-01", t0, [1])).Code);
    }
}
