namespace Mes.Terminal.Presentation.Station;

/// <summary>
/// 화면 계약(MVP 의 V). 표준 WinForms 와 DevExpress 구현이 이 인터페이스 하나만 맞추면 된다(docs/DEVEXPRESS_PLAN.md).
/// 모든 호출은 UI 스레드에서 온다고 가정(Presenter 는 await 후 동기화 컨텍스트로 복귀).
/// </summary>
public interface IStationView
{
    void Render(StationViewModel model);
    void ShowFeedback(Feedback feedback);
    void SetMode(ScanMode mode);
    void SetBusy(bool busy);
    void SetConnection(bool online);

    /// <summary>상단 고정 안내(업데이트 필요 등). null 이면 숨김.</summary>
    void ShowNotice(string? text, Tone tone);

    void SetRefreshSeconds(int seconds);
}
