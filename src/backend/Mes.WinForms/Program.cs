using System.Reflection;
using System.Security.Cryptography;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Demo;
using Mes.Terminal.Presentation.Startup;
using Mes.Terminal.Presentation.Station;

namespace Mes.WinForms;

/// <summary>
/// 현장 단말 진입점(30·31단계).
///   Mes.WinForms.exe --demo [--capture out.png] [--as-version 0.9.0]   서버 없이(메모리 데모). --capture 는 화면 PNG 저장 후 종료(CI)
///   Mes.WinForms.exe --api http://mes:5000 --equipment CHG-03 [--user op.park]
/// 시작 순서: 버전 확인(익명) → [필수면 차단] → 사원증 로그인 → 체크인(원격 설정) → 스테이션 화면(10분마다 체크인).
/// </summary>
internal static class Program
{
    private static readonly TimeSpan CheckInEvery = TimeSpan.FromMinutes(10);

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        TerminalSettings settings;
        try
        {
            settings = TerminalSettings.Load(args);
        }
        catch (ArgumentException e)
        {
            MessageBox.Show(e.Message, "MES 단말", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        var version = settings.AsVersion ?? CurrentVersion();
        IClock clock = new SystemClock();
        using var http = new HttpClient { BaseAddress = new Uri(settings.ApiBaseUrl), Timeout = TimeSpan.FromSeconds(5) };
        ITerminalApi api = settings.Demo ? new DemoTerminalApi(clock) : new HttpTerminalApi(http);

        // 1) 버전 확인: 최소 버전 미만이면 로그인 화면도 띄우지 않는다(AS-08)
        GateResult gate;
        try
        {
            gate = UpdateGate.AtStartup(api.CheckVersionAsync(settings.TerminalId, version).GetAwaiter().GetResult());
        }
        catch (TerminalApiException e)
        {
            gate = UpdateGate.Unreachable(e.Message);
        }
        if (gate.Action == GateAction.Block)
        {
            using var blocked = new BlockedForm(gate, settings, version);
            if (settings.CapturePath is { } p) blocked.Shown += (_, _) => Capture(blocked, p);
            Application.Run(blocked);
            return 3;
        }

        // 2) 로그인
        var user = settings.User ?? (settings.Demo ? "op.park" : null);
        if (user is null || !settings.Demo)
        {
            using var login = new LoginForm(settings.EquipmentId);
            login.Presenter = new Mes.Terminal.Presentation.Login.LoginPresenter(login, api);
            if (user is not null) login.Shown += async (_, _) => await login.Presenter.LoginAsync(user);
            if (login.ShowDialog() != DialogResult.OK || login.Session is null) return 1;
            user = login.Session.UserId;
        }

        // 3) 체크인: 원격 설정(담당 설비·스캐너 기준·새로고침 주기)
        TerminalCheckInResponse? checkIn = null;
        try
        {
            checkIn = api.CheckInAsync(settings.TerminalId, new TerminalCheckInRequest(version, settings.EquipmentId)).GetAwaiter().GetResult();
        }
        catch (TerminalApiException e) when (e.Code == "not_found")
        {
            MessageBox.Show($"등록되지 않은 단말입니다({settings.TerminalId}). 관리자에게 단말 등록을 요청하세요.", "MES 단말", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 4;
        }
        catch (TerminalApiException)
        {
            // 체크인 실패는 작업을 막지 않는다(로컬 설정으로 시작, 다음 주기에 재시도)
        }
        var options = checkIn is null ? StationOptions.For(settings.EquipmentId) : TerminalConfigMapper.ToOptions(checkIn.Config, settings.EquipmentId);

        using var form = new StationForm(settings with { EquipmentId = options.EquipmentId }, user);
        // 스캔 키: 단말ID + 난수(재시도 시 Presenter 가 같은 키를 재사용). Presentation 라이브러리는 결정적이어야 하므로 여기서 주입.
        var terminal = settings.TerminalId;
        form.Presenter = new StationPresenter(form, api, clock, () => $"{terminal}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}", options);
        if (checkIn is not null)
        {
            form.SetRefreshSeconds(TerminalConfigMapper.RefreshSeconds(checkIn.Config));
            var g = UpdateGate.AtStartup(checkIn.Version);
            if (g.Action == GateAction.Notify) form.ShowNotice($"{g.Title} — {g.Detail}", Tone.Neutral);
        }
        using var checkInTimer = new System.Windows.Forms.Timer { Interval = (int)CheckInEvery.TotalMilliseconds };
        checkInTimer.Tick += async (_, _) => await form.Presenter.CheckInAsync(terminal, version);
        form.Shown += (_, _) => checkInTimer.Start();

        if (settings.CapturePath is { } path)
        {
            form.Shown += async (_, _) =>
            {
                await form.Presenter.StartAsync();
                await form.Presenter.HandleScanAsync("TD009"); // 결과 패널이 보이게 한 번 투입
                Capture(form, path);
            };
        }
        Application.Run(form);
        return 0;
    }

    private static string CurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    /// <summary>
    /// 창 전체(제목 표시줄 포함)를 PNG 로. DrawToBitmap 은 Form 의 비클라이언트 영역까지 그리므로 비트맵은 창 크기(Size)여야 한다 —
    /// ClientSize 로 만들면 아래·오른쪽이 잘린다(41단계 windows CI 캡처로 발견).
    /// </summary>
    private static void Capture(Form form, string path)
    {
        form.PerformLayout();
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        form.Close();
    }
}
