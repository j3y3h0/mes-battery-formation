using Mes.Contracts;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Scanning;

namespace Mes.Terminal.Presentation.Station;

/// <summary>
/// 작업자 문구. 원칙: 제목은 "무엇이 문제인가" 한 줄(멀리서 읽힘), 본문은 "무엇을 하라" + 서버 상세.
/// 서버 오류 코드(ProblemDetails code)만 보고 고른다 → 서버 문구가 바뀌어도 단말 행동은 그대로.
/// </summary>
public static class OperatorMessages
{
    /// <summary>화면 아래 상태줄. 데모(서버 없이 내장 데이터)는 '연결됨'이라고 하지 않는다 — 머리줄의 "데모(서버 없음)"과 어긋나지 않게.</summary>
    public static string StatusLine(bool online, bool demo, string updated)
    {
        var conn = demo ? "● 데모 데이터(서버 없음)" : online ? "● 서버 연결됨" : "✖ 서버 연결 끊김 — 스캔은 연결 후 다시";
        return $"{conn} · {updated} · 개인 프로젝트 / 가상 공장";
    }

    public static Feedback ForError(TerminalApiException e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var (tone, title, action) = e.Code switch
        {
            "station_wrong_operation" => (Tone.Critical, "공정이 맞지 않습니다", "트레이를 꺼내 올바른 설비로 옮기세요."),
            "tray_on_hold" => (Tone.Critical, "보류 셀이 있습니다", "투입하지 말고 품질 담당자를 호출하세요."),
            "tray_in_process" => (Tone.Serious, "아직 공정 중입니다", "설비 완료 표시 후 배출하세요."),
            "tray_not_here" => (Tone.Serious, "이 설비의 트레이가 아닙니다", "트레이 번호와 설비를 확인하세요."),
            "tray_finished" => (Tone.Warning, "공정이 끝난 트레이입니다", "출하·창고 이동 대상입니다."),
            "tray_empty" => (Tone.Warning, "빈 트레이입니다", "셀 적재 후 다시 스캔하세요."),
            "not_found" => (Tone.Serious, "등록되지 않은 바코드입니다", "트레이 라벨을 확인하거나 반장을 호출하세요."),
            "forbidden" => (Tone.Serious, "권한이 없습니다", "작업자 계정으로 로그인했는지 확인하세요."),
            "unauthorized" => (Tone.Serious, "로그인이 만료되었습니다", "사원증을 다시 스캔하세요."),
            TerminalApiException.NetworkCode => (Tone.Serious, "서버 연결이 끊겼습니다", "같은 트레이를 다시 스캔하세요(중복 처리되지 않음)."),
            _ when e.IsTransient => (Tone.Serious, "서버가 잠시 응답하지 않습니다", "같은 트레이를 다시 스캔하세요(중복 처리되지 않음)."),
            _ => (Tone.Serious, "처리하지 못했습니다", "반장을 호출하세요."),
        };
        return new Feedback(tone, title, $"{action}\n{e.Message}");
    }

    public static Feedback ForResult(StationTrackResult r, ScanMode mode)
    {
        ArgumentNullException.ThrowIfNull(r);
        return r.Outcome switch
        {
            StationOutcomes.Already => new(Tone.Warning, $"{r.TrayId} 이미 투입됨", r.Message),
            StationOutcomes.Arrived => new(Tone.Good, $"✔ {r.TrayId} 도착 등록", r.Message),
            StationOutcomes.Started => new(Tone.Good, $"✔ {r.TrayId} 투입", r.Message),
            StationOutcomes.Completed => new(Tone.Good, $"✔ {r.TrayId} 배출 · 공정 완료", r.Message),
            _ => new(Tone.Good, mode == ScanMode.TrackIn ? $"✔ {r.TrayId} 투입" : $"✔ {r.TrayId} 배출", r.Message),
        };
    }

    public static Feedback ForRejectedInput(WedgeRejectReason reason) => reason switch
    {
        WedgeRejectReason.ManualEntryNotAllowed => new(Tone.Warning, "스캐너로 읽어 주세요", "키보드 수기 입력은 받지 않습니다(번호 오입력 방지)."),
        WedgeRejectReason.TooLong => new(Tone.Warning, "바코드를 다시 읽어 주세요", "입력이 너무 깁니다. 스캐너 설정(종결 문자)을 확인하세요."),
        _ => new(Tone.Warning, "바코드를 다시 읽어 주세요", "읽은 값이 너무 짧습니다."),
    };

    public static Feedback ForBarcode(Barcode b) => b.Kind switch
    {
        BarcodeKind.Cell => new(Tone.Warning, "셀 바코드입니다", $"{b.Value} — 트레이 바코드를 스캔하세요."),
        BarcodeKind.Badge => new(Tone.Neutral, "이미 로그인되어 있습니다", "작업자를 바꾸려면 [로그아웃] 후 사원증을 스캔하세요."),
        _ => new(Tone.Warning, "알 수 없는 바코드", $"'{b.Value}' — 트레이 라벨인지 확인하세요."),
    };

    public static string ModeTitle(ScanMode m) => m == ScanMode.TrackIn ? "투입 스캔" : "배출 스캔";
}
