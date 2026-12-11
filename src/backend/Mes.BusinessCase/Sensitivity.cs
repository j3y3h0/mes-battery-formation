using System.Globalization;
using System.Text;

namespace Mes.BusinessCase;

/// <summary>
/// 민감도 분석: 가장 영향이 큰 가정값(비가동 감소율, 공헌이익)을 흔들었을 때 순효과·회수기간.
/// "가정값이 틀리면 결론이 바뀌는가?"에 답하기 위한 표.
/// </summary>
public static class Sensitivity
{
    public static readonly double[] DowntimeReductions = { 0.0, 0.05, 0.10, 0.15 };
    public static readonly decimal[] Margins = { 3_500m, 7_000m };

    public static string ToMarkdownTable(RoiAssumptions baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("| 비가동 감소율 | 공헌이익(원/셀) | 연 순효과(원) | 회수기간(개월) |\n");
        sb.Append("|---:|---:|---:|---:|\n");
        foreach (var m in Margins)
        foreach (var d in DowntimeReductions)
        {
            var r = RoiCalculator.Calculate(baseline with { DowntimeReductionFromPareto = d, CellContributionMargin = m });
            sb.Append(c, $"| {d:P0} | {m:N0} | {r.NetAnnualBenefit:N0} | {r.PaybackMonths:F1} |\n");
        }
        return sb.ToString();
    }
}
