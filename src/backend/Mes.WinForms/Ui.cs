using Mes.Terminal.Presentation.Station;

namespace Mes.WinForms;

/// <summary>
/// 컨트롤 생성·색을 한 곳에 모은다. DevExpress 로 바꿀 때 이 파일과 폼 두 개만 바뀐다(docs/DEVEXPRESS_PLAN.md).
/// 현장 기준: 장갑 터치 → 버튼 최소 높이 72px, 글자 18pt 이상, 결과는 2m 거리에서 읽히게 28pt.
/// 색은 웹(29단계)과 같은 상태 팔레트이고 항상 아이콘·글자를 함께 쓴다.
/// </summary>
internal static class Ui
{
    public const string FontName = "Malgun Gothic";
    public static readonly Font Body = new(FontName, 16f);
    public static readonly Font Big = new(FontName, 20f, FontStyle.Bold);
    public static readonly Font Huge = new(FontName, 28f, FontStyle.Bold);
    public static readonly Font Small = new(FontName, 12f);

    public static readonly Color Surface = Color.FromArgb(0xF4, 0xF5, 0xF7);
    public static readonly Color Ink = Color.FromArgb(0x1F, 0x23, 0x28);
    public static readonly Color Muted = Color.FromArgb(0x5F, 0x66, 0x70);
    public static readonly Color Accent = Color.FromArgb(0x25, 0x7D, 0xE0);

    public static Color Fill(Tone t) => t switch
    {
        Tone.Good => Color.FromArgb(0x0A, 0xAC, 0x23),
        Tone.Warning => Color.FromArgb(0xFB, 0xB3, 0x15),
        Tone.Serious => Color.FromArgb(0xF1, 0x8A, 0x59),
        Tone.Critical => Color.FromArgb(0xDC, 0x3C, 0x3D),
        _ => Color.FromArgb(0xE3, 0xE6, 0xEA),
    };

    /// <summary>채움색 위 글자색: 노랑·주황·회색 위는 검정, 초록·빨강 위는 흰색(대비 확보).</summary>
    public static Color OnFill(Tone t) => t is Tone.Good or Tone.Critical ? Color.White : Ink;

    public static Button BigButton(string text, EventHandler onClick, int width = 220, int height = 72)
    {
        var b = new Button
        {
            Text = text,
            Font = Big,
            Size = new Size(width, height),
            Margin = new Padding(6),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = Ink,
            TabStop = false, // 스캐너의 Enter 가 포커스된 버튼을 누르지 않게
            UseMnemonic = false,
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(0xC5, 0xCB, 0xD3);
        b.Click += onClick;
        return b;
    }

    public static Label Title(string text) => new()
    {
        Text = text,
        Font = Big,
        ForeColor = Ink,
        AutoSize = false,
        Height = 38,
        Dock = DockStyle.Top,
        TextAlign = ContentAlignment.MiddleLeft,
    };

    /// <summary>세로 목록. 줄 폭은 목록 폭에 맞춘다(고정 폭이면 1024px 화면에서 가로로 잘림 — 41단계 windows 캡처로 발견).</summary>
    public static FlowLayoutPanel Stack()
    {
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.White,
            Padding = new Padding(6),
        };
        p.ClientSizeChanged += (_, _) => FitWidth(p);
        p.ControlAdded += (_, _) => FitWidth(p);
        return p;
    }

    /// <summary>자식 폭 = 목록 안쪽 폭(세로 스크롤바가 생기면 ClientSize 가 줄어 자동 반영).</summary>
    public static void FitWidth(FlowLayoutPanel p)
    {
        var w = p.ClientSize.Width - p.Padding.Horizontal;
        if (w <= 0) return;
        foreach (Control c in p.Controls) c.Width = Math.Max(120, w - c.Margin.Horizontal);
    }

    public static void Replace(Control host, IEnumerable<Control> children)
    {
        host.SuspendLayout();
        foreach (Control c in host.Controls.Cast<Control>().ToList())
        {
            host.Controls.Remove(c);
            c.Dispose();
        }
        foreach (var c in children) host.Controls.Add(c);
        host.ResumeLayout();
    }
}
