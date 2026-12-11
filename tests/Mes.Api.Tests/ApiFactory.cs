using System.Net.Http.Headers;
using System.Net.Http.Json;
using Mes.Api.Endpoints;
using Mes.Domain.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mes.Api.Tests;

/// <summary>API 를 TestServer 로 띄움. DB = 테스트마다 임시 SQLite 파일, 시계 고정, 서명 키 = 테스트 전용 값(비밀 아님).</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private static int _n;
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero); // KST 09:00
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"mes-api-test-{Environment.ProcessId}-{Interlocked.Increment(ref _n)}.db");
    private readonly Action<IServiceCollection>? _services;
    private readonly Dictionary<string, string?> _settings;

    public ApiFactory(Action<IServiceCollection>? services = null, Dictionary<string, string?>? settings = null)
    {
        _services = services;
        _settings = settings ?? new();
    }

    public ManualClock Clock { get; } = new(Start);

    protected override void ConfigureWebHost(IWebHostBuilder b)
    {
        b.UseEnvironment("Testing");
        b.UseSetting("Mes:Database:Provider", "Sqlite");
        b.UseSetting("Mes:Database:ConnectionString", $"Data Source={_dbPath};Pooling=False");
        b.UseSetting("Mes:Auth:SigningKey", "test-only-signing-key-not-a-secret-0123456789");
        foreach (var kv in _settings) b.UseSetting(kv.Key, kv.Value);
        b.ConfigureServices(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IClock>(Clock));
            _services?.Invoke(s);
        });
    }

    public async Task<HttpClient> ClientAs(string userId)
    {
        var c = CreateClient();
        var res = await c.PostAsJsonAsync("/api/v1/auth/token", new LoginRequest(userId));
        res.EnsureSuccessStatusCode();
        var t = (await res.Content.ReadFromJsonAsync<TokenResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", t.AccessToken);
        return c;
    }

    public async Task<string> TokenFor(string userId)
    {
        using var c = CreateClient();
        var res = await c.PostAsJsonAsync("/api/v1/auth/token", new LoginRequest(userId));
        return (await res.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && File.Exists(_dbPath)) File.Delete(_dbPath); // 이 테스트가 만든 임시 파일만
    }
}
