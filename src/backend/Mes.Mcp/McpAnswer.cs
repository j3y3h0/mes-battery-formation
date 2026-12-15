using System.Text.Json;
using System.Text.Json.Serialization;
using Mes.Application.Insights;
using ModelContextProtocol;

namespace Mes.Mcp;

/// <summary>
/// 도구 응답 하나. 문장마다 근거가 붙고(<see cref="InsightSentence"/>), Data 는 API 원본 응답(그대로 — 도구가 숫자를 새로 만들지 않음).
/// Source 는 호출한 API 경로라서 같은 질문을 사람이 화면·API 로 다시 확인할 수 있다.
/// </summary>
public sealed record McpAnswer(string Tool, string Source, IReadOnlyList<InsightSentence> Sentences, string? Caution, JsonElement Data, DateTimeOffset? AsOf = null)
{
    /// <summary>상관 ≠ 원인 문구(36단계 인사이트와 같은 원칙). 숫자를 넣지 않는다.</summary>
    public const string CorrelationCaution = "원인 후보는 상관이지 원인이 아닙니다. 홀드·레시피 변경 같은 조치는 현장 확인 뒤 사람이 기존 승인 흐름으로 결정합니다.";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글을 \uXXXX 로 바꾸지 않게(사람·모델 모두 읽기 쉽게)
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// 모든 문장이 근거를 가지고, 문장 속 숫자가 모두 근거에 있어야 내보낸다(<see cref="InsightGuard.UnsupportedNumbers"/> 재사용).
    /// 실패하면 응답 대신 오류 — 근거 없는 숫자를 모델에 넘기지 않는다.
    /// </summary>
    public string ToJson()
    {
        foreach (var s in Sentences)
        {
            if (s.Evidence.Count == 0) throw new McpException($"mcp_ungrounded: 근거 없는 문장 '{s.Text}'");
            var bad = InsightGuard.UnsupportedNumbers(s);
            if (bad.Count > 0) throw new McpException($"mcp_ungrounded: '{s.Text}' 의 숫자 {string.Join(", ", bad)} 가 근거에 없음");
        }
        if (Caution is not null && InsightGuard.UnsupportedNumbers(new InsightSentence("caution", Caution, [])).Count > 0)
            throw new McpException("mcp_ungrounded: 주의 문구에 숫자");
        return JsonSerializer.Serialize(this, Json);
    }

    /// <summary>API 가 돌려준 문장 배열(InsightSentence JSON)을 그대로 옮긴다.</summary>
    public static IReadOnlyList<InsightSentence> SentencesFrom(JsonElement array) =>
        array.ValueKind != JsonValueKind.Array ? [] :
        array.EnumerateArray().Select(s => new InsightSentence(
            s.GetProperty("kind").GetString() ?? "",
            s.GetProperty("text").GetString() ?? "",
            s.GetProperty("evidence").EnumerateArray().Select(e => new Evidence(e.GetProperty("key").GetString() ?? "", e.GetProperty("value").GetString() ?? "")).ToList()))
        .ToList();
}
