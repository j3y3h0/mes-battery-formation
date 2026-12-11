using System.Diagnostics;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Login;

namespace Mes.WinForms;

/// <summary>사원증 스캔 로그인. 데모 서버(DemoLogin)에서는 계정 버튼으로도 들어갈 수 있다.</summary>
internal sealed class LoginForm : Form, ILoginView
{
    private readonly Label _msg = new() { Dock = DockStyle.Top, Height = 80, Font = Ui.Big, TextAlign = ContentAlignment.MiddleCenter, Name = "LoginMessage" };

    public LoginForm(string equipmentId)
    {
        Text = $"MES 현장 단말 로그인 · {equipmentId} (개인 프로젝트 / 가상 공장)";
        Name = "LoginForm";
        ClientSize = new Size(900, 520);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Surface;
        KeyPreview = true;
        var title = new Label { Text = "사원증을 스캔하세요", Dock = DockStyle.Top, Height = 120, Font = Ui.Huge, TextAlign = ContentAlignment.MiddleCenter };
        var demo = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(40, 10, 40, 10) };
        demo.Controls.Add(new Label { Text = "데모 계정:", AutoSize = true, Font = Ui.Body, Margin = new Padding(0, 24, 12, 0) });
        foreach (var u in new[] { "op.park", "sv.choi", "maint.kim" })
            demo.Controls.Add(Ui.BigButton(u, async (_, _) => { if (Presenter is not null) await Presenter.LoginAsync(u); }, 200, 72));
        Controls.Add(demo);
        Controls.Add(_msg);
        Controls.Add(title);
    }

    public LoginPresenter? Presenter { get; set; }
    public TerminalSession? Session { get; private set; }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.Enter or Keys.Tab)
        {
            _ = Presenter?.OnKeyAsync('\r', Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar)) _ = Presenter?.OnKeyAsync(e.KeyChar, Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency);
        e.Handled = true;
        base.OnKeyPress(e);
    }

    public void ShowMessage(string text, bool isError)
    {
        _msg.Text = text;
        _msg.ForeColor = isError ? Ui.Fill(Mes.Terminal.Presentation.Station.Tone.Critical) : Ui.Ink;
    }

    public void SetBusy(bool busy) => UseWaitCursor = busy;

    public void Complete(TerminalSession session)
    {
        Session = session;
        DialogResult = DialogResult.OK;
        Close();
    }
}
