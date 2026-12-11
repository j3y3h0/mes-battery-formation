using System.Globalization;
using Mes.Contracts;

namespace Mes.Terminal.Presentation.Station;

/// <summary>색 의미(웹과 같은 상태 팔레트). 색만으로 전달하지 않도록 화면은 항상 아이콘·글자를 함께 쓴다.</summary>
public enum Tone
{
    Neutral = 0,
    Good = 1,
    Warning = 2,
    Serious = 3,
    Critical = 4,
}

public enum ScanMode
{
    TrackIn = 1,
    TrackOut = 2,
}

public sealed record Feedback(Tone Tone, string Title, string Detail);

public sealed record TrayRow(string TrayId, string Text, Tone Tone);

public sealed record AlarmRow(Guid Id, string Text, string Since, Tone Tone, bool CanAcknowledge);

public sealed record DowntimeRow(Guid Id, string Text, bool Overdue, bool Selected);

public sealed record ReasonButton(string Code, string Label);

public sealed record StationViewModel(
    string Header, string StateText, Tone StateTone, string Updated,
    IReadOnlyList<TrayRow> Trays, IReadOnlyList<AlarmRow> Alarms, IReadOnlyList<DowntimeRow> Downtime,
    IReadOnlyList<ReasonButton> Reasons, bool ReasonsEnabled);

/// <summary>StationDto → 화면 모델. 순수 함수: 문구·정렬·색 규칙을 여기서 테스트한다(뷰는 그리기만).</summary>
public static class StationViewModelBuilder
{
    /// <summary>현장 표시 시각은 KST 고정(공장 소재지). 단말 OS 시간대 설정에 영향받지 않게 한다.</summary>
    public static readonly TimeSpan Kst = TimeSpan.FromHours(9);

    public const int MaxReasonButtons = 12;

    public static StationViewModel Build(StationDto s, Guid? selectedDowntime)
    {
        ArgumentNullException.ThrowIfNull(s);
        var (stateText, stateTone) = State(s.State);
        var since = s.Since is { } at ? $" · {Duration(s.ServerTime - at)}" : "";
        var trays = s.Trays.Select(t =>
        {
            var (txt, tone) = t.Status switch
            {
                "IN_PROCESS" => ("▶ 공정 중", Tone.Good),
                "WAITING" => ("◷ 시작 대기", Tone.Neutral),
                _ => ("⇥ 배출 대기", Tone.Warning),
            };
            var hold = t.OnHold > 0 ? $" · 보류 {t.OnHold}" : "";
            return new TrayRow(t.TrayId, $"{t.TrayId}  {txt}  ({t.Cells}셀{hold})", t.OnHold > 0 ? Tone.Serious : tone);
        }).ToList();

        var alarms = s.Alarms.Select(a =>
        {
            var tone = a.Severity switch { "Critical" => Tone.Critical, "Warning" => Tone.Warning, _ => Tone.Neutral };
            var icon = a.Severity switch { "Critical" => "⛔", "Warning" => "⚠", _ => "ℹ" };
            var sev = a.Severity switch { "Critical" => "치명", "Warning" => "경고", _ => "정보" };
            var cnt = a.Count > 1 ? $" ×{a.Count}" : "";
            var state = a.Acknowledged ? " · 확인됨" : a.State == "Cleared" ? " · 해제(미확인)" : "";
            return new AlarmRow(a.Id, $"{icon} {sev}  {a.Code}  {a.Description}{cnt}{state}", Local(a.RaisedAt), tone, !a.Acknowledged);
        }).ToList();

        // 선택 없으면 가장 오래된 건을 기본 선택(현장: 버튼 한 번으로 끝나게)
        var sel = DefaultSelection(s, selectedDowntime);
        var downtime = s.PendingDowntime.Select(d =>
        {
            var end = d.EndedAt is null ? "진행 중" : Local(d.EndedAt.Value);
            var overdue = d.IsOverdue ? "⏰ 기한 지남 · " : ""; // 맨 앞: 단말 버튼 폭이 모자라면 끝(원인)부터 잘림. 둘째 줄(\n)은 WinForms 버튼이 그리지 않음(CI 캡처)
            return new DowntimeRow(d.Id, $"{overdue}{Local(d.StartedAt)} ~ {end}  {d.DurationMinutes.ToString("0.#", CultureInfo.InvariantCulture)}분  ({Cause(d.Cause)})",
                d.IsOverdue, d.Id == sel);
        }).ToList();

        var reasons = s.Reasons.Take(MaxReasonButtons).Select(r => new ReasonButton(r.Code, r.Name)).ToList();
        return new StationViewModel($"{s.EquipmentId}  {s.Name}  [{s.OperationCode}]", stateText + since, stateTone,
            $"갱신 {Local(s.ServerTime)}", trays, alarms, downtime, reasons, downtime.Count > 0);
    }

    public static Guid? DefaultSelection(StationDto s, Guid? selected) =>
        selected is { } id && s.PendingDowntime.Any(d => d.Id == id) ? id : s.PendingDowntime.FirstOrDefault()?.Id;

    public static (string Text, Tone Tone) State(string state) => state switch
    {
        "Running" => ("▶ 가동", Tone.Good),
        "Idle" => ("◷ 대기", Tone.Neutral),
        "Completed" => ("⇥ 완료 · 배출 대기", Tone.Warning),
        "Alarm" => ("⛔ 알람 정지", Tone.Critical),
        "Maintenance" => ("🔧 정비", Tone.Serious),
        "Offline" => ("✖ 통신 두절", Tone.Serious),
        _ => (state, Tone.Neutral),
    };

    public static string Local(DateTimeOffset t) => t.ToOffset(Kst).ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Duration(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours}시간 {d.Minutes}분" : $"{Math.Max(0, (int)d.TotalMinutes)}분";

    private static string Cause(string cause) => cause switch
    {
        "Alarm" => "알람",
        "Idle" => "대기",
        "Maintenance" => "정비",
        "Offline" => "통신",
        _ => cause,
    };
}
