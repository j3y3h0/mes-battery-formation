using System.Security.Cryptography;
using Mes.Domain.Common;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Demo;
using Mes.Terminal.Presentation.Station;

namespace Mes.WinForms;

/// <summary>
/// 현장 단말 진입점(30단계).
///   Mes.WinForms.exe --demo [--capture out.png]      서버 없이(메모리 데모). --capture 는 화면을 PNG 로 저장하고 종료(CI 캡처용)
///   Mes.WinForms.exe --api http://mes:5000 --equipment CHG-03 [--user op.park]
/// </summary>
internal static class Program
{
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

        IClock clock = new SystemClock();
        using var http = new HttpClient { BaseAddress = new Uri(settings.ApiBaseUrl), Timeout = TimeSpan.FromSeconds(5) };
        ITerminalApi api = settings.Demo ? new DemoTerminalApi(clock) : new HttpTerminalApi(http);

        var user = settings.User ?? (settings.Demo ? "op.park" : null);
        if (user is null || !settings.Demo)
        {
            using var login = new LoginForm(settings.EquipmentId);
            login.Presenter = new Mes.Terminal.Presentation.Login.LoginPresenter(login, api);
            if (user is not null) login.Shown += async (_, _) => await login.Presenter.LoginAsync(user);
            if (login.ShowDialog() != DialogResult.OK || login.Session is null) return 1;
            user = login.Session.UserId;
        }

        using var form = new StationForm(settings, user);
        // 스캔 키: 단말ID + 난수(재시도 시 Presenter 가 같은 키를 재사용). Presentation 라이브러리는 결정적이어야 하므로 여기서 주입.
        var terminal = settings.TerminalId;
        form.Presenter = new StationPresenter(form, api, clock, () => $"{terminal}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}", StationOptions.For(settings.EquipmentId));

        if (settings.CapturePath is { } path)
        {
            form.Shown += async (_, _) =>
            {
                await form.Presenter.StartAsync();
                await form.Presenter.HandleScanAsync("TD009"); // 결과 패널이 보이게 한 번 투입
                using var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.ClientSize));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                form.Close();
            };
        }
        Application.Run(form);
        return 0;
    }
}
