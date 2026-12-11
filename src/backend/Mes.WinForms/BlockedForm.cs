using Mes.Terminal.Presentation.Startup;
using Mes.Terminal.Presentation.Station;

namespace Mes.WinForms;

/// <summary>필수 업데이트·서버 연결 불가 시 화면. 작업 화면으로 넘어가는 경로가 없다(31단계 최소 버전 강제).</summary>
internal sealed class BlockedForm : Form
{
    public BlockedForm(GateResult gate, TerminalSettings settings, string version)
    {
        Text = $"MES 현장 단말 · {settings.TerminalId} (개인 프로젝트 / 가상 공장)";
        Name = "BlockedForm";
        ClientSize = new Size(1000, 560);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Surface;
        var title = new Label
        {
            Text = "⛔ " + gate.Title, Dock = DockStyle.Top, Height = 110, Font = Ui.Huge, Name = "BlockedTitle",
            BackColor = Ui.Fill(Tone.Critical), ForeColor = Ui.OnFill(Tone.Critical), TextAlign = ContentAlignment.MiddleCenter,
        };
        var detail = new Label { Text = gate.Detail, Dock = DockStyle.Fill, Font = Ui.Body, Padding = new Padding(32), Name = "BlockedDetail" };
        var info = new Label { Text = $"단말 {settings.TerminalId} · 현재 버전 {version} · 서버 {(settings.Demo ? "데모" : settings.ApiBaseUrl)}", Dock = DockStyle.Bottom, Height = 36, Font = Ui.Small, ForeColor = Ui.Muted, Padding = new Padding(16, 0, 0, 0) };
        var close = Ui.BigButton("닫기", (_, _) => Close(), 200, 72);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 90, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12) };
        bar.Controls.Add(close);
        Controls.Add(detail);
        Controls.Add(bar);
        Controls.Add(info);
        Controls.Add(title);
    }
}
