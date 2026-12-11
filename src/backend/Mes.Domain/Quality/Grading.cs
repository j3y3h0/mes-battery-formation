using Mes.Domain.Common;
using Mes.Domain.Tracking;

namespace Mes.Domain.Quality;

/// <summary>그레이딩 입력 측정값.</summary>
/// <param name="CapacityAh">화성 방전 용량</param>
/// <param name="Ocv0V">충방전 종료 시 개방전압</param>
/// <param name="Ocv1V">에이징 후 OCV/IR 측정기 개방전압</param>
/// <param name="IrMilliOhm">ACIR(1 kHz)</param>
/// <param name="AgingDays">OCV0 ~ OCV1 경과 일수</param>
public sealed record CellMeasurement(double CapacityAh, double Ocv0V, double Ocv1V, double IrMilliOhm, double AgingDays)
{
    /// <summary>
    /// 자가방전율 K [mV/day] = (OCV0 − OCV1) × 1000 ÷ 일수.
    /// 측정 분해능(0.001 mV/day)으로 반올림한다. 반올림하지 않으면 부동소수점 오차(1.0000000000002)로
    /// 경계값 셀이 한 등급 낮게 판정된다 — 경계값 테스트에서 발견.
    /// </summary>
    public double SelfDischargeMvPerDay => AgingDays <= 0
        ? throw new DomainException("grading_aging_days", "에이징 일수는 0보다 커야 합니다.")
        : Math.Round((Ocv0V - Ocv1V) * 1000.0 / AgingDays, 3, MidpointRounding.AwayFromZero);
}

/// <summary>등급 하나의 하한/상한. 용량은 이상(≥), IR·K 는 이하(≤). 경계값은 해당 등급에 포함.</summary>
public sealed record GradeBand(Grade Grade, double MinCapacityAh, double MaxIrMilliOhm, double MaxSelfDischarge);

public sealed record GradingResult(Grade Grade, string CriteriaVersion, IReadOnlyList<string> Reasons);

/// <summary>
/// 그레이딩 판정 기준(버전 관리). 셀에는 판정에 쓴 기준 버전이 기록된다(AS-13).
/// 판정: OCV 범위 밖 → NG / 밴드 A→B→C 순서로 첫 번째로 만족하는 등급 / 아무것도 못 만족 → NG.
/// </summary>
public sealed class GradingCriteria
{
    private readonly List<GradeBand> _bands = new();

    private GradingCriteria() { Version = ItemCode = CreatedBy = ""; }

    public GradingCriteria(string version, string itemCode, DateTimeOffset effectiveFrom, double minOcvV, double maxOcvV,
        IEnumerable<GradeBand> bands, string createdBy)
    {
        Version = Guard.NotBlank(version, "기준 버전");
        ItemCode = Guard.NotBlank(itemCode, "품목");
        EffectiveFrom = effectiveFrom;
        if (minOcvV >= maxOcvV) throw new DomainException("grading_ocv_range", "OCV 하한은 상한보다 작아야 합니다.");
        MinOcvV = minOcvV;
        MaxOcvV = maxOcvV;
        _bands.AddRange(bands.OrderBy(b => b.Grade));
        CreatedBy = Guard.NotBlank(createdBy, "작성자");
        Validate();
    }

    public string Version { get; private set; }
    public string ItemCode { get; private set; }
    public DateTimeOffset EffectiveFrom { get; private set; }
    public double MinOcvV { get; private set; }
    public double MaxOcvV { get; private set; }
    public IReadOnlyList<GradeBand> Bands => _bands;
    public string CreatedBy { get; private set; }

    private void Validate()
    {
        var expected = new[] { Grade.A, Grade.B, Grade.C };
        if (!_bands.Select(b => b.Grade).SequenceEqual(expected))
            throw new DomainException("grading_bands", "밴드는 A, B, C 3개여야 합니다.");
        for (var i = 1; i < _bands.Count; i++)
        {
            var hi = _bands[i - 1];
            var lo = _bands[i];
            // 상위 등급은 하위 등급보다 항상 엄격해야 한다(단조성). 아니면 B 가 A 보다 쉬운 기준이 안 되는 모순.
            if (hi.MinCapacityAh < lo.MinCapacityAh || hi.MaxIrMilliOhm > lo.MaxIrMilliOhm || hi.MaxSelfDischarge > lo.MaxSelfDischarge)
                throw new DomainException("grading_monotonic", $"{hi.Grade} 밴드는 {lo.Grade} 밴드보다 엄격해야 합니다.");
        }
    }

    public GradingResult Classify(CellMeasurement m)
    {
        ArgumentNullException.ThrowIfNull(m);
        var reasons = new List<string>();
        if (m.Ocv1V < MinOcvV || m.Ocv1V > MaxOcvV)
        {
            reasons.Add($"OCV {m.Ocv1V:F3}V 범위 밖 [{MinOcvV}, {MaxOcvV}]");
            return new(Grade.NG, Version, reasons);
        }
        var k = m.SelfDischargeMvPerDay;
        foreach (var b in _bands)
        {
            if (m.CapacityAh >= b.MinCapacityAh && m.IrMilliOhm <= b.MaxIrMilliOhm && k <= b.MaxSelfDischarge)
                return new(b.Grade, Version, reasons);
            reasons.Add(Explain(b, m, k));
        }
        return new(Grade.NG, Version, reasons);
    }

    private static string Explain(GradeBand b, CellMeasurement m, double k)
    {
        var parts = new List<string>();
        if (m.CapacityAh < b.MinCapacityAh) parts.Add($"용량 {m.CapacityAh:F2}<{b.MinCapacityAh}");
        if (m.IrMilliOhm > b.MaxIrMilliOhm) parts.Add($"IR {m.IrMilliOhm:F3}>{b.MaxIrMilliOhm}");
        if (k > b.MaxSelfDischarge) parts.Add($"K {k:F2}>{b.MaxSelfDischarge}");
        return $"{b.Grade} 미달: {string.Join(", ", parts)}";
    }

    /// <summary>CELL-P55 기준 v1 (가정값).</summary>
    public static GradingCriteria P55V1(DateTimeOffset effectiveFrom) => new(
        "GC-P55-v1", "CELL-P55", effectiveFrom, 3.60, 3.75,
        new[]
        {
            new GradeBand(Grade.A, 55.0, 1.00, 1.0),
            new GradeBand(Grade.B, 54.0, 1.20, 2.0),
            new GradeBand(Grade.C, 53.0, 1.50, 3.0),
        },
        "qa.lee");
}

/// <summary>판정 기준 이력. 특정 시점에 유효한 기준을 고른다(과거 판정 재현 가능).</summary>
public sealed class GradingCriteriaBook
{
    private readonly List<GradingCriteria> _versions = new();

    public IReadOnlyList<GradingCriteria> Versions => _versions;

    public void Add(GradingCriteria c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (_versions.Any(v => v.Version == c.Version))
            throw new DomainException("grading_version_dup", $"기준 버전 {c.Version} 이 이미 있습니다.");
        if (_versions.Any(v => v.ItemCode == c.ItemCode && v.EffectiveFrom >= c.EffectiveFrom))
            throw new DomainException("grading_effective_order", "새 기준의 적용 시작 시각은 기존 기준보다 뒤여야 합니다(과거 소급 금지).");
        _versions.Add(c);
    }

    public GradingCriteria EffectiveAt(string itemCode, DateTimeOffset at) =>
        _versions.Where(v => v.ItemCode == itemCode && v.EffectiveFrom <= at).MaxBy(v => v.EffectiveFrom)
        ?? throw new DomainException("grading_no_criteria", $"{itemCode} 의 {at:u} 시점 판정 기준이 없습니다.");
}
