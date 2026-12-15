using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Mes.Application.Insights;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Mes.Mcp;

/// <summary>
/// MES 조회 도구 7개. 전부 <c>ReadOnly = true, Destructive = false</c> 이고 API 를 GET 으로만 부른다.
/// 도구는 숫자를 계산하지 않는다 — API(규칙·통계, 36단계)의 값을 문장 + 근거로 옮길 뿐이고, 모든 문장은 <see cref="McpAnswer.ToJson"/> 의 근거 검사를 통과해야 나간다.
/// 홀드·레시피 변경·권고 승인 같은 쓰기 도구는 없다(테스트로 강제).
/// </summary>
public sealed class MesQueryTools(IMesReadApi api)
{
    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);

    [McpServerTool(Name = "equipment_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("설비 ID로 현황판의 현재 상태, 활성 알람 수, 통신 지연 여부를 조회한다.")]
    public async Task<string> EquipmentStatus([Description("설비 ID (예: CHG-03)")] string equipmentId, CancellationToken ct = default)
    {
        const string path = "/api/v1/dashboard";
        var board = await api.GetAsync(path, ct).ConfigureAwait(false);
        foreach (var row in board.GetProperty("equipment").EnumerateArray())
        {
            var id = row.GetProperty("id").GetString();
            if (string.IsNullOrEmpty(id) || !id.Equals(equipmentId.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            var state = row.GetProperty("state").GetString() ?? throw new McpException("설비 상태 누락");
            var alarms = Fmt.I(row.GetProperty("activeAlarms").GetInt32());
            var delayed = row.GetProperty("communicationStale").GetBoolean();
            var stale = delayed ? "있음" : "없음";
            var label = delayed ? "통신 지연으로 현재 상태 미확인, 마지막 기록" : "현황판 상태";
            var sentence = new InsightSentence("equipment", $"설비 {id} {label} {state}, 활성 알람 {alarms}건, 통신 지연 {stale}.",
                [new("설비", id), new("상태", state), new("활성 알람", alarms), new("통신 지연", stale)]);
            return new McpAnswer("equipment_status", "GET " + path, [sentence], null, row, board.GetProperty("at").GetDateTimeOffset()).ToJson();
        }
        throw new McpException("equipment_not_found: 현황판에 없는 설비입니다.");
    }

    [McpServerTool(Name = "trace_cell", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("셀 ID 로 역추적: 상태·등급·홀드, 거친 공정마다 설비·트레이·슬롯·레시피 버전·결과, 화성 측정값(용량·OCV·IR).")]
    public async Task<string> TraceCell([Description("셀 ID")] string cellId, CancellationToken ct = default)
    {
        var path = $"/api/v1/cells/{Uri.EscapeDataString(cellId)}/trace";
        var d = await api.GetAsync(path, ct).ConfigureAwait(false);
        var cell = d.GetProperty("cell");
        var id = Text(cell, "cellId") ?? cellId;
        var status = Text(cell, "status") ?? "-";
        var grade = Text(cell, "grade") ?? "없음";
        var hold = cell.TryGetProperty("isOnHold", out var h) && h.GetBoolean() ? "예" : "아니오";
        var list = new List<InsightSentence>
        {
            new("cell", $"셀 {id}: 상태 {status}, 등급 {grade}, 홀드 {hold}.", [new("셀", id), new("상태", status), new("등급", grade), new("홀드", hold)]),
        };
        foreach (var s in d.GetProperty("steps").EnumerateArray())
        {
            var op = Text(s, "operationCode") ?? "-";
            var eq = Text(s, "equipmentId") ?? "-";
            var tray = Text(s, "trayId") ?? "-";
            var slot = Int(s, "slot");
            var recipe = Text(s, "recipeCode");
            var ver = Int(s, "recipeVersion");
            var result = Text(s, "result") ?? "진행 중";
            var at = s.GetProperty("startedAt").GetDateTimeOffset().ToOffset(Kst).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var ev = new List<Evidence> { new("공정", op), new("설비", eq), new("트레이", tray), new("시작(KST)", at), new("결과", result) };
            var text = $"{op}: {at} KST 시작, 설비 {eq}, 트레이 {tray}";
            if (slot is int sl) { text += $" 슬롯 {Fmt.I(sl)}"; ev.Add(new("슬롯", Fmt.I(sl))); }
            if (recipe is not null) { text += $", 레시피 {recipe}"; ev.Add(new("레시피", recipe)); }
            if (ver is int v) { text += $" v{Fmt.I(v)}"; ev.Add(new("레시피 버전", Fmt.I(v))); }
            list.Add(new("step", text + $", 결과 {result}.", ev));
        }
        if (d.TryGetProperty("measurement", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            var parts = new List<string>();
            var ev = new List<Evidence>();
            void Add(string key, string label, string unit)
            {
                if (m.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.Number)
                {
                    var t = x.GetDouble().ToString("0.###", CultureInfo.InvariantCulture);
                    parts.Add($"{label} {t} {unit}");
                    ev.Add(new(label, t));
                }
            }
            Add("capacityAh", "용량", "Ah");
            Add("ocv1V", "OCV", "V");
            Add("irMilliOhm", "IR", "mΩ");
            if (parts.Count > 0) list.Add(new("measurement", "화성 측정: " + string.Join(", ", parts) + ".", ev));
        }
        return new McpAnswer("trace_cell", "GET " + path, list, null, d).ToJson();
    }

    [McpServerTool(Name = "defect_spike", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("기간 [from, to) 의 NG 율을 직전 7일과 비교해 급증인지(z ≥ 3) 판정하고, 급증이면 설비·레시피·시간대별 원인 후보(상관)를 돌려준다. 기간을 빼면 최근 24시간, 최대 31일.")]
    public async Task<string> DefectSpike(
        [Description("시작 시각 ISO 8601(예: 2026-12-01T08:00:00+09:00). 생산일은 KST 08:00 시작")] string? from = null,
        [Description("끝 시각 ISO 8601(포함하지 않음)")] string? to = null, CancellationToken ct = default)
    {
        var path = "/api/v1/insights/defects" + Range(from, to);
        var d = await api.GetAsync(path, ct).ConfigureAwait(false);
        return new McpAnswer("defect_spike", "GET " + path, McpAnswer.SentencesFrom(d.GetProperty("sentences")), McpAnswer.CorrelationCaution, d, d.GetProperty("to").GetDateTimeOffset()).ToJson();
    }

    [McpServerTool(Name = "downtime_pareto", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("기간 [from, to) 비가동 패턴: 사유·설비·시간대 파레토, 같은 설비·사유 24시간 3회 이상 반복, 설비별 MTTR/MTBF, 기한 넘긴 사유 미입력. 기간을 빼면 최근 24시간.")]
    public async Task<string> DowntimePareto(
        [Description("시작 시각 ISO 8601")] string? from = null, [Description("끝 시각 ISO 8601(포함하지 않음)")] string? to = null, CancellationToken ct = default)
    {
        var path = "/api/v1/insights/downtime" + Range(from, to);
        var d = await api.GetAsync(path, ct).ConfigureAwait(false);
        return new McpAnswer("downtime_pareto", "GET " + path, McpAnswer.SentencesFrom(d.GetProperty("sentences")), null, d).ToJson();
    }

    [McpServerTool(Name = "oee", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("설비별 OEE = 가용률 × 성능 × 품질. from·to 를 빼면 현재 교대, 주면 그 기간.")]
    public async Task<string> Oee(
        [Description("시작 시각 ISO 8601(to 와 함께)")] string? from = null, [Description("끝 시각 ISO 8601")] string? to = null, CancellationToken ct = default)
    {
        if ((from is null) != (to is null)) throw new McpException("mcp_range: from 과 to 는 함께 주거나 둘 다 빼야 합니다.");
        var path = from is null ? "/api/v1/oee/current" : "/api/v1/oee/window" + Range(from, to);
        var d = await api.GetAsync(path, ct).ConfigureAwait(false);
        var list = new List<InsightSentence>();
        foreach (var o in d.EnumerateArray())
        {
            var eq = Text(o, "equipmentId") ?? "-";
            string P(string k) => Fmt.Pct(o.GetProperty(k).GetDouble());
            var (oee, a, p, q) = (P("oee"), P("availability"), P("performance"), P("quality"));
            list.Add(new("oee", $"{eq} OEE {oee} = 가용률 {a} × 성능 {p} × 품질 {q}.",
                [new("설비", eq), new("OEE", oee), new("가용률", a), new("성능", p), new("품질", q)]));
        }
        return new McpAnswer("oee", "GET " + path, list, null, d).ToJson();
    }

    [McpServerTool(Name = "spc_alarms", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("SPC 이상 신호로 생긴 홀드 권고 목록(열린 것만 또는 전체). 권고를 승인·기각하지는 않는다 — 승인은 품질 담당자가 화면에서.")]
    public async Task<string> SpcAlarms([Description("true(기본)면 열린 권고만")] bool openOnly = true, CancellationToken ct = default)
    {
        var path = "/api/v1/spc/recommendations?openOnly=" + (openOnly ? "true" : "false");
        var d = await api.GetAsync(path, ct).ConfigureAwait(false);
        var n = d.GetArrayLength();
        var label = openOnly ? "열린 홀드 권고" : "홀드 권고";
        var list = new List<InsightSentence> { new("spc", $"{label} {Fmt.I(n)}건.", [new(label, Fmt.I(n))]) };
        foreach (var r in d.EnumerateArray())
        {
            var code = Text(r, "characteristicCode") ?? "-";
            var rule = Text(r, "rule") ?? "-";
            var desc = Text(r, "description") ?? "";
            var status = Text(r, "status") ?? "-";
            var cells = Fmt.I(r.GetProperty("affectedCells").GetInt32());
            list.Add(new("spc", $"{code} {rule}({status}): {desc} — 영향 셀 {cells}.",
                [new("특성", code), new("규칙", rule), new("상태", status), new("설명", desc), new("영향 셀", cells)]));
        }
        return new McpAnswer("spc_alarms", "GET " + path, list, null, d).ToJson();
    }

    [McpServerTool(Name = "daily_report", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("생산일(KST 08:00 시작) 일일 리포트: 생산·품질·불량 원인 후보·비가동·반복 정지·미입력 문장과 근거. 규칙 기반, 사람 검토 전.")]
    public async Task<string> DailyReport([Description("생산일 yyyy-MM-dd")] string day, CancellationToken ct = default)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dd))
            throw new McpException("mcp_day: day 는 yyyy-MM-dd 형식이어야 합니다.");
        var path = "/api/v1/insights/daily?day=" + dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var d = await api.GetAsync(path, ct).ConfigureAwait(false);
        var sentences = McpAnswer.SentencesFrom(d.GetProperty("sentences"));
        var caution = sentences.Any(s => s.Kind == "defect-candidate") ? McpAnswer.CorrelationCaution : null;
        return new McpAnswer("daily_report", "GET " + path, sentences, caution, d).ToJson();
    }

    private static string Range(string? from, string? to)
    {
        var q = new List<string>();
        if (from is not null) q.Add("from=" + Uri.EscapeDataString(ParseTime(from, "from").ToString("O", CultureInfo.InvariantCulture)));
        if (to is not null) q.Add("to=" + Uri.EscapeDataString(ParseTime(to, "to").ToString("O", CultureInfo.InvariantCulture)));
        return q.Count == 0 ? "" : "?" + string.Join("&", q);
    }

    private static DateTimeOffset ParseTime(string s, string name) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t : throw new McpException($"mcp_time: {name} 는 ISO 8601 시각이어야 합니다.");

    private static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int? Int(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
}
