using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Scanning;

namespace Mes.Terminal.Presentation.Login;

public interface ILoginView
{
    void ShowMessage(string text, bool isError);
    void SetBusy(bool busy);
    void Complete(TerminalSession session);
}

/// <summary>사원증(U:{id}) 스캔 로그인. 단말 작업에 필요한 권한(ScanTray)이 없으면 들이지 않는다.</summary>
public sealed class LoginPresenter
{
    public const string RequiredPermission = "ScanTray";
    private readonly ILoginView _view;
    private readonly ITerminalApi _api;
    private readonly KeyboardWedgeDecoder _decoder;
    private bool _busy;

    public LoginPresenter(ILoginView view, ITerminalApi api, WedgeOptions? wedge = null)
    {
        _view = view;
        _api = api;
        _decoder = new KeyboardWedgeDecoder(wedge);
    }

    public Task OnKeyAsync(char c, long timestampMs)
    {
        var r = _decoder.Feed(c, timestampMs);
        if (r is null) return Task.CompletedTask;
        if (!r.IsAccepted)
        {
            _view.ShowMessage("사원증을 스캐너로 읽어 주세요.", true);
            return Task.CompletedTask;
        }
        var b = BarcodeParser.Parse(r.Text);
        if (b.Kind != BarcodeKind.Badge)
        {
            _view.ShowMessage("사원증 바코드가 아닙니다.", true);
            return Task.CompletedTask;
        }
        return LoginAsync(b.Value);
    }

    public async Task LoginAsync(string userId)
    {
        if (_busy) return;
        _busy = true;
        _view.SetBusy(true);
        try
        {
            var s = await _api.LoginAsync(userId);
            if (!s.Permissions.Contains(RequiredPermission))
            {
                _view.ShowMessage($"{userId} 계정은 트레이 투입·배출 권한이 없습니다.", true);
                return;
            }
            _view.Complete(s);
        }
        catch (TerminalApiException e)
        {
            _view.ShowMessage(e.Code == TerminalApiException.NetworkCode ? "서버에 연결할 수 없습니다. 네트워크를 확인하세요." : $"로그인 실패: {e.Message}", true);
        }
        finally
        {
            _busy = false;
            _view.SetBusy(false);
        }
    }
}
