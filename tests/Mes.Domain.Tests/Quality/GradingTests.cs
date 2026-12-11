using Mes.Domain.Common;
using Mes.Domain.Quality;
using Mes.Domain.Tracking;

namespace Mes.Domain.Tests.Quality;

public class GradingTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly GradingCriteria C = GradingCriteria.P55V1(T);

    // OCV0 3.700, AgingDays 3 → K = (3.700 − ocv1) × 1000 / 3
    private static CellMeasurement M(double cap, double ir, double k, double ocv1 = 3.680) =>
        new(cap, ocv1 + (k * 3 / 1000.0), ocv1, ir, 3);

    [Theory]
    // 용량 경계
    [InlineData(55.0, 0.9, 0.5, Grade.A)]
    [InlineData(54.999, 0.9, 0.5, Grade.B)]
    [InlineData(54.0, 0.9, 0.5, Grade.B)]
    [InlineData(53.999, 0.9, 0.5, Grade.C)]
    [InlineData(53.0, 0.9, 0.5, Grade.C)]
    [InlineData(52.999, 0.9, 0.5, Grade.NG)]
    // IR 경계
    [InlineData(56, 1.00, 0.5, Grade.A)]
    [InlineData(56, 1.001, 0.5, Grade.B)]
    [InlineData(56, 1.20, 0.5, Grade.B)]
    [InlineData(56, 1.201, 0.5, Grade.C)]
    [InlineData(56, 1.50, 0.5, Grade.C)]
    [InlineData(56, 1.501, 0.5, Grade.NG)]
    // K 경계
    [InlineData(56, 0.9, 1.0, Grade.A)]
    [InlineData(56, 0.9, 1.01, Grade.B)]
    [InlineData(56, 0.9, 2.0, Grade.B)]
    [InlineData(56, 0.9, 3.0, Grade.C)]
    [InlineData(56, 0.9, 3.01, Grade.NG)]
    // 가장 나쁜 항목이 등급을 결정
    [InlineData(56, 1.10, 2.5, Grade.C)]
    public void 경계값_판정(double cap, double ir, double k, Grade expected)
    {
        var r = C.Classify(M(cap, ir, k));
        Assert.Equal(expected, r.Grade);
        Assert.Equal("GC-P55-v1", r.CriteriaVersion);
    }

    [Theory]
    [InlineData(3.60, Grade.A)]
    [InlineData(3.75, Grade.A)]
    [InlineData(3.5999, Grade.NG)]
    [InlineData(3.7501, Grade.NG)]
    public void OCV_범위(double ocv1, Grade expected) => Assert.Equal(expected, C.Classify(M(56, 0.9, 0.5, ocv1)).Grade);

    [Fact]
    public void NG_판정은_사유를_설명한다()
    {
        var r = C.Classify(M(52, 1.6, 4));
        Assert.Equal(3, r.Reasons.Count);
        Assert.Contains("용량", r.Reasons[2]);
        Assert.Contains("IR", r.Reasons[2]);
        Assert.Contains("K", r.Reasons[2]);
    }

    [Fact]
    public void 자가방전율_계산과_0일_거부()
    {
        Assert.Equal(10.0, new CellMeasurement(55, 3.70, 3.67, 1, 3).SelfDischargeMvPerDay, 9);
        Assert.Throws<DomainException>(() => new CellMeasurement(55, 3.7, 3.6, 1, 0).SelfDischargeMvPerDay);
    }

    [Fact]
    public void 등급_밴드는_단조적이어야_한다()
    {
        var ex = Assert.Throws<DomainException>(() => new GradingCriteria("x", "CELL-P55", T, 3.6, 3.75, new[]
        {
            new GradeBand(Grade.A, 54, 1.0, 1),
            new GradeBand(Grade.B, 55, 1.2, 2),
            new GradeBand(Grade.C, 53, 1.5, 3),
        }, "qa"));
        Assert.Equal("grading_monotonic", ex.Code);
        Assert.Equal("grading_bands", Assert.Throws<DomainException>(() => new GradingCriteria("x", "CELL-P55", T, 3.6, 3.75, new[] { new GradeBand(Grade.A, 54, 1.0, 1) }, "qa")).Code);
        Assert.Equal("grading_ocv_range", Assert.Throws<DomainException>(() => new GradingCriteria("x", "CELL-P55", T, 3.8, 3.75, C.Bands, "qa")).Code);
    }

    [Fact]
    public void 시점별_유효_기준을_고르고_소급_등록은_금지()
    {
        var book = new GradingCriteriaBook();
        book.Add(C);
        var v2 = new GradingCriteria("GC-P55-v2", "CELL-P55", T.AddDays(10), 3.60, 3.75, new[]
        {
            new GradeBand(Grade.A, 55.2, 1.00, 1.0),
            new GradeBand(Grade.B, 54.0, 1.20, 2.0),
            new GradeBand(Grade.C, 53.0, 1.50, 3.0),
        }, "qa.lee");
        book.Add(v2);
        Assert.Equal("GC-P55-v1", book.EffectiveAt("CELL-P55", T.AddDays(5)).Version);
        Assert.Equal("GC-P55-v2", book.EffectiveAt("CELL-P55", T.AddDays(10)).Version);
        // 같은 측정값이 기준 버전에 따라 다른 등급 → 셀에 버전을 남겨야 하는 이유
        var m = M(55.1, 0.9, 0.5);
        Assert.Equal(Grade.A, book.EffectiveAt("CELL-P55", T.AddDays(5)).Classify(m).Grade);
        Assert.Equal(Grade.B, book.EffectiveAt("CELL-P55", T.AddDays(11)).Classify(m).Grade);
        Assert.Equal("grading_no_criteria", Assert.Throws<DomainException>(() => book.EffectiveAt("CELL-P55", T.AddDays(-1))).Code);
        Assert.Equal("grading_version_dup", Assert.Throws<DomainException>(() => book.Add(C)).Code);
        var backdated = new GradingCriteria("GC-P55-v0", "CELL-P55", T.AddDays(1), 3.6, 3.75, C.Bands, "qa");
        Assert.Equal("grading_effective_order", Assert.Throws<DomainException>(() => book.Add(backdated)).Code);
    }
}
