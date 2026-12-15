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

    [Fact]
    public void 개발_환경_밖에서_메모리_데모를_차단한다()
    {
        using var factory = new ApiFactory(settings: new() { ["Mes:Database:Provider"] = "InMemory" });
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Development", error.Message);
    }
}
