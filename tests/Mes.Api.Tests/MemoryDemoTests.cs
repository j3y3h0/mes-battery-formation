using System.Net.Http.Json;
using System.Text.Json;
using Mes.Api.Endpoints;
using System.Net;
using Microsoft.AspNetCore.Hosting;

namespace Mes.Api.Tests;

public class MemoryDemoTests
{
    [Fact]
    public async Task 개발용_메모리_데모는_연결문자열_없이_데모_계정을_조회한다()
    {
        using var factory = new ApiFactory(settings: new()
        {
            ["Mes:Database:Provider"] = "InMemory",
            ["Mes:Database:ConnectionString"] = "invalid",
            ["Mes:Demo:Seed"] = "true",
        });
        using var app = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/demo-users")).StatusCode);
    }

    [Theory]
    [InlineData("normal", 0, "Running", 0)]
    [InlineData("spike", 17, "Running", 0)]
    [InlineData("stale", 0, "Running", 0)]
    [InlineData("fault", 0, "Alarm", 1)]
    public async Task 시나리오별_판정과_설비_상태가_조회된다(string mode, int ng, string state, int alarms)
    {
        using var factory = new ApiFactory(settings: new()
        {
            ["Mes:Database:Provider"] = "InMemory",
            ["Mes:Demo:Seed"] = "true",
            ["Mes:Demo:Scenario"] = mode,
            ["Mes:Demo:RandomSeed"] = "73",
        });
        using var app = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        using var client = app.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/auth/token", new LoginRequest("sv.choi"));
        var token = await login.Content.ReadFromJsonAsync<TokenResponse>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token!.AccessToken);
        var board = await client.GetFromJsonAsync<JsonElement>("/api/v1/dashboard");
        var charger = board.GetProperty("equipment").EnumerateArray().Single(e => e.GetProperty("id").GetString() == "CHG-03");
        var delayed = board.GetProperty("equipment").EnumerateArray()
            .Where(e => e.GetProperty("communicationStale").GetBoolean())
            .Select(e => e.GetProperty("id").GetString()).ToArray();
        Assert.Equal(mode == "stale" ? new[] { "CHG-03" } : Array.Empty<string>(), delayed);
        Assert.Equal(state, charger.GetProperty("state").GetString());
        Assert.Equal(alarms, board.GetProperty("openAlarms").GetInt32());
        Assert.Equal(alarms, charger.GetProperty("activeAlarms").GetInt32());
        var defects = await client.GetFromJsonAsync<JsonElement>("/api/v1/insights/defects");
        Assert.Equal(64, defects.GetProperty("baselineCells").GetInt32());
        Assert.Equal(0, defects.GetProperty("baselineNg").GetInt32());
        Assert.Equal(64, defects.GetProperty("cells").GetInt32());
        Assert.Equal(ng, defects.GetProperty("ng").GetInt32());
        Assert.Equal(mode == "spike", defects.GetProperty("isSpike").GetBoolean());
        if (mode == "spike")
            Assert.Contains(defects.GetProperty("candidates").EnumerateArray(),
                x => x.GetProperty("value").GetString() == "CHG-03" && x.GetProperty("ng").GetInt32() == 16);
    }

    [Fact]
    public void 개발_환경_밖에서_메모리_데모를_차단한다()
    {
        using var factory = new ApiFactory(settings: new() { ["Mes:Database:Provider"] = "InMemory" });
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Development", error.Message);
    }
}
