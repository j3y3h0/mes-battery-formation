using System.Globalization;
using System.Text.RegularExpressions;

namespace Mes.Application.Insights;

/// <summary>
/// 인사이트 제공자(36단계). 지금 구현은 규칙·통계(<see cref="RuleBasedInsightProvider"/>)뿐이고, 외부 AI API 는 쓰지 않는다.
/// LLM 을 붙인다면 이 인터페이스 뒤의 '문장 다듬기' 자리에만 들어간다(docs/AI.md):
/// 숫자·후보 계산은 규칙 구현이 하고, LLM 출력은 <see cref="InsightGuard"/> 를 통과해야 하며, 조치는 사람이 승인한다.
/// </summary>
public interface IInsightProvider
{
    /// <summary>제공자 이름(보고서에 함께 남겨 누가 만든 문장인지 추적).</summary>
    string Name { get; }

    /// <summary>판정 시각 기준 [from, to) 의 NG 율이 기준 기간보다 높은지, 높다면 설비·레시피·시간대 중 어디에 몰렸는지.</summary>
    Task<DefectSpikeInsight> AnalyzeDefectsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>[from, to) 비가동 패턴: 사유·설비·시간대 파레토, 반복 정지, 설비별 MTTR/MTBF.</summary>
    Task<DowntimePatternInsight> SummarizeDowntimeAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>생산일(KST 08:00 시작) 일일 리포트 문장.</summary>
    Task<DailyInsightReport> DailyReportAsync(DateOnly day, CancellationToken ct = default);
}

/// <summary>문장의 근거 한 항목. 문장에 나오는 모든 숫자는 근거 값 어딘가에 있어야 한다(<see cref="InsightGuard"/>).</summary>
public sealed record Evidence(string Key, string Value);

/// <summary>리포트 문장 1개 + 근거. Kind: production / quality / defect-candidate / downtime / repeat / overdue / caution.</summary>
public sealed record InsightSentence(string Kind, string Text, IReadOnlyList<Evidence> Evidence);

/// <summary>판정된 셀 1개(분석 입력). At = 판정 시각, FormationStartedAt = 화성 시작(시간대 축).</summary>
public sealed record CellOutcome(string CellId, string? EquipmentId, string? Recipe, DateTimeOffset? FormationStartedAt, DateTimeOffset At, bool Ng);

/// <summary>NG 가 몰린 요인 후보. 상관이지 인과가 아니다.</summary>
/// <param name="Dimension">설비 / 레시피 / 시간대</param>
/// <param name="Lift">요인 안 NG 율 ÷ 요인 밖 NG 율</param>
/// <param name="Z">두 비율 차이 z(합동 분산). 기본 3 이상만 후보(다중 비교)</param>
/// <param name="ConfoundedWith">다른 축의 후보와 NG 셀이 80 % 이상 겹치면 그 후보(둘 중 무엇이 원인인지 데이터로 못 가름)</param>
public sealed record DefectFactor(string Dimension, string Value, int Cells, int Ng, double Rate, double RateOthers, double Lift, double Z, string? ConfoundedWith);

public sealed record DefectSpikeInsight(
    DateTimeOffset From, DateTimeOffset To,
    int Cells, int Ng, double? Rate,
    int BaselineCells, int BaselineNg, double? BaselineRate,
    double? SpikeZ, bool IsSpike,
    IReadOnlyList<DefectFactor> Candidates,
    IReadOnlyList<InsightSentence> Sentences);

/// <summary>비가동 1건(분석 입력).</summary>
public sealed record DowntimeInput(
    string EquipmentId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string? ReasonCode,
    bool IsMicroStop, bool IsPlanned, bool IsUnclassified, DateTimeOffset DueAt, DateTimeOffset? RecordedAt);

public sealed record ParetoItem(string Key, int Count, double Minutes, double Share);

/// <summary>같은 설비·같은 사유가 24시간 안에 3번 이상(해당 창의 최대 건수).</summary>
public sealed record RepeatPattern(string EquipmentId, string ReasonCode, int Count, DateTimeOffset First, DateTimeOffset Last);

/// <summary>MTTR = 비가동 분 ÷ 정지 수, MTBF = 가동 시간 ÷ 정지 수(창 안, 순간정지 제외).</summary>
public sealed record EquipmentReliability(string EquipmentId, int Stops, double DowntimeMinutes, double? MttrMinutes, double? MtbfHours);

public sealed record DowntimePatternInsight(
    DateTimeOffset From, DateTimeOffset To,
    int Stops, int MicroStops, double DowntimeMinutes, double? NoReasonShare, int Overdue,
    IReadOnlyList<ParetoItem> ByReason, IReadOnlyList<ParetoItem> ByEquipment, IReadOnlyList<ParetoItem> ByTimeBand,
    IReadOnlyList<RepeatPattern> Repeats, IReadOnlyList<EquipmentReliability> Reliability,
    IReadOnlyList<InsightSentence> Sentences);

public sealed record DailyInsightReport(DateOnly Day, DateTimeOffset GeneratedAt, string GeneratedBy, IReadOnlyList<InsightSentence> Sentences)
{
    /// <summary>사람이 읽는 형태(문장 + 근거 각주).</summary>
    public string ToMarkdown()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"## 일일 리포트 {Day:yyyy-MM-dd} (생성: {GeneratedBy}, 규칙 기반 — 사람 검토 전)\n\n");
        foreach (var s in Sentences)
            sb.Append(CultureInfo.InvariantCulture, $"- {s.Text}  \n  <sub>근거: {string.Join(", ", s.Evidence.Select(e => $"{e.Key}={e.Value}"))}</sub>\n");
        return sb.ToString();
    }
}

/// <summary>
/// 문장 검증기. 문장에 나온 숫자가 근거에 없으면 '근거 없는 숫자'로 본다.
/// 규칙 구현은 항상 통과해야 하고(테스트), LLM 이 문장을 다듬는다면 그 출력도 이 검사를 통과해야 게시 후보가 된다.
/// </summary>
public static partial class InsightGuard
{
    [GeneratedRegex(@"\d+(?:[.,]\d+)*")]
    private static partial Regex Number();

    private static IEnumerable<string> Numbers(string s) => Number().Matches(s).Select(m => m.Value.Replace(",", "", StringComparison.Ordinal));

    /// <summary>근거에 없는 숫자 목록(비어 있으면 통과).</summary>
    public static IReadOnlyList<string> UnsupportedNumbers(InsightSentence s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var known = s.Evidence.SelectMany(e => Numbers(e.Value)).ToHashSet(StringComparer.Ordinal);
        return Numbers(s.Text).Where(n => !known.Contains(n)).Distinct(StringComparer.Ordinal).ToList();
    }

    public static bool IsGrounded(InsightSentence s) => s.Evidence.Count > 0 && UnsupportedNumbers(s).Count == 0;
}

/// <summary>숫자 표기(문장과 근거가 같은 함수를 써야 검증이 성립).</summary>
public static class Fmt
{
    public static string Pct(double ratio) => (ratio * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    public static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    public static string I(int v) => v.ToString(CultureInfo.InvariantCulture);
}
