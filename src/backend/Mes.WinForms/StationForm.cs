using System.Diagnostics;
using Mes.Terminal.Presentation.Station;

namespace Mes.WinForms;

/// <summary>
/// 설비 앞 단말 화면(MVP 의 View). 로직 없음: 그리기와 입력 전달만 — 규칙은 StationPresenter(net8.0, 테스트됨).
/// 키보드 웨지: KeyPreview 로 모든 글자를 Presenter 디코더에 넘기고, Enter·Tab 은 여기서 먹는다(버튼 오작동 방지).
/// </summary>
internal sealed class StationForm : Form, IStationView
{
    private readonly Label _header = new() { Dock = DockStyle.Fill, Font = Ui.Big, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
    private readonly Label _state = new() { Dock = DockStyle.Right, Width = 360, Font = Ui.Big, TextAlign = ContentAlignment.MiddleCenter, AccessibleName = "설비 상태" };
    private readonly Label _user = new() { Dock = DockStyle.Right, Width = 300, Font = Ui.Small, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 0, 12, 0) };
    private readonly Button _in;
    private readonly Button _out;
    private readonly Panel _feedback = new() { Dock = DockStyle.Top, Height = 128, Padding = new Padding(18, 10, 18, 10), AccessibleName = "처리 결과" };
    private readonly Label _fbTitle = new() { Dock = DockStyle.Top, Height = 54, Font = Ui.Huge, AutoSize = false, AutoEllipsis = true, Name = "FeedbackTitle" };
    private readonly Label _fbDetail = new() { Dock = DockStyle.Fill, Font = Ui.Body, AutoSize = false, AutoEllipsis = true, Name = "FeedbackDetail" };
    private readonly FlowLayoutPanel _trays = Ui.Stack();
    private readonly FlowLayoutPanel _alarms = Ui.Stack();
    private readonly FlowLayoutPanel _downtime = Ui.Stack();
    private readonly FlowLayoutPanel _reasons = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White, Padding = new Padding(6) };
    private readonly Label _footer = new() { Dock = DockStyle.Bottom, Height = 30, Font = Ui.Small, ForeColor = Ui.Muted, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
    private readonly Label _notice = new() { Dock = DockStyle.Top, Height = 0, Font = Ui.Body, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(16, 0, 0, 0), Name = "Notice" };
    private readonly System.Windows.Forms.Timer _refresh = new();
    private bool _online = true;
    private readonly bool _demo;
    private string _updated = "";

    public StationForm(TerminalSettings settings, string userId)
    {
        Text = $"MES 현장 단말 · {settings.EquipmentId} (개인 프로젝트 / 가상 공장)";
        Name = "StationForm";
        BackColor = Ui.Surface;
        Font = Ui.Body;
        ClientSize = new Size(1280, 800);
        MinimumSize = new Size(1024, 700);
        KeyPreview = true;
        _demo = settings.Demo;
        _user.Text = $"작업자 {userId}{(settings.Demo ? " · 데모(서버 없음)" : "")}";

        var top = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Ui.Ink };
        top.Controls.Add(_header);
        top.Controls.Add(_user);
        top.Controls.Add(_state);

        _in = Ui.BigButton("▼ 투입 스캔 (F1)", (_, _) => Presenter?.SetMode(ScanMode.TrackIn), 300, 80);
        _out = Ui.BigButton("▲ 배출 스캔 (F2)", (_, _) => Presenter?.SetMode(ScanMode.TrackOut), 300, 80);
        _in.Name = "ModeIn";
        _out.Name = "ModeOut";
        var refresh = Ui.BigButton("⟳ 새로고침 (F5)", async (_, _) => await RefreshSafe(), 260, 80);
        var modes = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 96, Padding = new Padding(6), BackColor = Ui.Surface };
        modes.Controls.AddRange(new Control[] { _in, _out, refresh, new Label { Text = "트레이 라벨을 스캔하세요 · 모드 바코드: CMD:IN / CMD:OUT", AutoSize = true, Font = Ui.Small, ForeColor = Ui.Muted, Margin = new Padding(12, 32, 0, 0) } });

        _feedback.Controls.Add(_fbDetail);
        _feedback.Controls.Add(_fbTitle);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(6) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        grid.Controls.Add(Section("설비의 트레이", _trays), 0, 0);
        grid.Controls.Add(Section("알람", _alarms), 0, 1);
        grid.Controls.Add(Section("비가동 · 사유 입력 대기", _downtime), 1, 0);
        grid.Controls.Add(Section("사유 선택 (누르면 바로 기록)", _reasons), 1, 1);

        Controls.Add(grid);
        Controls.Add(_footer);
        Controls.Add(_feedback);
        Controls.Add(modes);
        Controls.Add(_notice);
        Controls.Add(top);

        ShowFeedback(new Feedback(Tone.Neutral, "트레이를 스캔하세요", "투입/배출 모드를 확인한 뒤 트레이 라벨을 읽으세요."));
        _refresh.Interval = Math.Max(5, settings.RefreshSeconds) * 1000;
        _refresh.Tick += async (_, _) => { if (Presenter is { IsBusy: false }) await RefreshSafe(); };
        Shown += async (_, _) =>
        {
            if (Presenter is not null) await Presenter.StartAsync();
            _refresh.Start();
        };
    }

    public StationPresenter? Presenter { get; set; }

    private static Control Section(string title, Control body)
    {
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6), BackColor = Ui.Surface };
        p.Controls.Add(body);
        p.Controls.Add(Ui.Title(title));
        return p;
    }

    private async Task RefreshSafe()
    {
        if (Presenter is not null) await Presenter.RefreshAsync();
    }

    // ---- 키보드 웨지 ----
    private static long NowMs() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Enter:
            case Keys.Tab:
                _ = Presenter?.OnKeyAsync('\r', NowMs());
                return true;
            case Keys.F1:
                Presenter?.SetMode(ScanMode.TrackIn);
                return true;
            case Keys.F2:
                Presenter?.SetMode(ScanMode.TrackOut);
                return true;
            case Keys.F5:
                _ = RefreshSafe();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar)) _ = Presenter?.OnKeyAsync(e.KeyChar, NowMs());
        e.Handled = true;
        base.OnKeyPress(e);
    }

    // ---- IStationView ----
    public void Render(StationViewModel m)
    {
        _header.Text = m.Header;
        _state.Text = m.StateText;
        _state.BackColor = Ui.Fill(m.StateTone);
        _state.ForeColor = Ui.OnFill(m.StateTone);
        _updated = m.Updated;
        UpdateFooter();

        Ui.Replace(_trays, m.Trays.Count == 0
            ? new Control[] { Line("트레이 없음", Tone.Neutral) }
            : m.Trays.Select(t => (Control)Line(t.Text, t.Tone)).ToArray());

        Ui.Replace(_alarms, m.Alarms.Count == 0
            ? new Control[] { Line("✔ 활성 알람 없음", Tone.Neutral) }
            : m.Alarms.Select(a =>
            {
                // 줄 = [알람 글자(남는 폭, 넘치면 …)][확인 버튼]. 폭은 목록이 맞춘다(Ui.FitWidth).
                var row = new Panel { Height = 68, Margin = new Padding(0, 2, 0, 2) }; // 두 줄까지: 치명 알람 설명이 … 로 사라지지 않게
                var text = Line($"{a.Since}  {a.Text}", a.Tone);
                text.Dock = DockStyle.Fill;
                text.Margin = Padding.Empty;
                row.Controls.Add(text);
                if (a.CanAcknowledge)
                {
                    var b = Ui.BigButton("확인", async (_, _) => { if (Presenter is not null) await Presenter.AcknowledgeAsync(a.Id); }, 110, 68);
                    b.Name = $"Ack_{a.Id:N}";
                    b.Dock = DockStyle.Right;
                    b.Margin = Padding.Empty;
                    row.Controls.Add(b);
                }
                return (Control)row;
            }).ToArray());

        Ui.Replace(_downtime, m.Downtime.Count == 0
            ? new Control[] { Line("✔ 사유 입력 대기 없음", Tone.Neutral) }
            : m.Downtime.Select(d =>
            {
                var b = Ui.BigButton((d.Selected ? "● " : "○ ") + d.Text, (_, _) => Presenter?.SelectDowntime(d.Id), 300, 68); // 두 줄까지(기한 지남 표시가 보이게)
                b.Font = Ui.Body;
                b.AutoEllipsis = false; // 켜면 첫 줄에서 잘려 둘째 줄(기한 지남)이 사라짐 — CI 캡처(a2c7875)로 확인
                b.TextAlign = ContentAlignment.MiddleLeft;
                b.BackColor = d.Selected ? Color.FromArgb(0xDC, 0xEB, 0xFB) : Color.White;
                if (d.Overdue) b.ForeColor = Ui.Fill(Tone.Critical);
                return (Control)b;
            }).ToArray());

        Ui.Replace(_reasons, m.Reasons.Select(r =>
        {
            var b = Ui.BigButton(r.Label, async (_, _) => { if (Presenter is not null) await Presenter.ChooseReasonAsync(r.Code); }, 300, 64);
            b.Font = Ui.Body;
            b.Enabled = m.ReasonsEnabled;
            b.Name = $"Reason_{r.Code}";
            return (Control)b;
        }).ToArray());
    }

    private static Label Line(string text, Tone tone) => new()
    {
        Text = text,
        AutoSize = false,
        AutoEllipsis = true, // 좁은 화면에서 잘리지 않고 … 로 끝남
        Size = new Size(300, 44), // 폭은 목록이 맞춘다(Ui.FitWidth)
        Font = Ui.Body,
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 0, 0, 0),
        Margin = new Padding(0, 2, 0, 2),
        BackColor = tone == Tone.Neutral ? Color.White : Ui.Fill(tone),
        ForeColor = tone == Tone.Neutral ? Ui.Ink : Ui.OnFill(tone),
    };

    public void ShowFeedback(Feedback f)
    {
        _feedback.BackColor = Ui.Fill(f.Tone);
        _fbTitle.ForeColor = _fbDetail.ForeColor = Ui.OnFill(f.Tone);
        _fbTitle.Text = f.Title;
        _fbDetail.Text = f.Detail;
        if (f.Tone is Tone.Critical or Tone.Serious) System.Media.SystemSounds.Hand.Play();
        else if (f.Tone == Tone.Good) System.Media.SystemSounds.Asterisk.Play();
    }

    public void SetMode(ScanMode mode)
    {
        foreach (var (b, m) in new[] { (_in, ScanMode.TrackIn), (_out, ScanMode.TrackOut) })
        {
            var on = m == mode;
            b.BackColor = on ? Ui.Accent : Color.White;
            b.ForeColor = on ? Color.White : Ui.Ink;
        }
        ShowFeedback(new Feedback(Tone.Neutral, OperatorMessages.ModeTitle(mode), "트레이 라벨을 스캔하세요."));
    }

    public void SetBusy(bool busy) => UseWaitCursor = busy;

    public void ShowNotice(string? text, Tone tone)
    {
        _notice.Text = text ?? "";
        _notice.Height = string.IsNullOrEmpty(text) ? 0 : 44;
        _notice.BackColor = Ui.Fill(tone == Tone.Neutral ? Tone.Warning : tone);
        _notice.ForeColor = Ui.OnFill(tone == Tone.Neutral ? Tone.Warning : tone);
    }

    public void SetRefreshSeconds(int seconds) => _refresh.Interval = Math.Max(5, seconds) * 1000;

    public void SetConnection(bool online)
    {
        _online = online;
        UpdateFooter();
    }

    private void UpdateFooter() =>
        _footer.Text = OperatorMessages.StatusLine(_online, _demo, _updated);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _refresh.Dispose();
        base.Dispose(disposing);
    }
}
