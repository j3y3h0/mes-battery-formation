using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Mes.Api.Tests;

/// <summary>36단계: 인사이트 API(조회 전용, 인증 필요, 문장마다 근거).</summary>
public class InsightApiTests
{
    [Fact]
    public async Task 인사이트는_인증이_필요하고_문장마다_근거를_돌려준다()
    {
        using var f = new ApiFactory();
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.CreateClient().GetAsync("/api/v1/insights/daily?day=2026-12-01")).StatusCode);

        var op = await f.ClientAs("op.park");
        var daily = await op.GetFromJsonAsync<JsonElement>("/api/v1/insights/daily?day=2026-12-01");
        Assert.Equal("rules-v1", daily.GetProperty("generatedBy").GetString());
        Assert.All(daily.GetProperty("sentences").EnumerateArray(), s => Assert.True(s.GetProperty("evidence").GetArrayLength() > 0));

        var md = await op.GetAsync("/api/v1/insights/daily.md?day=2026-12-01");
        Assert.Equal("text/markdown", md.Content.Headers.ContentType!.MediaType);
        Assert.Contains("근거:", await md.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync("/api/v1/insights/defects")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync("/api/v1/insights/downtime")).StatusCode);

        var tooLong = await op.GetAsync("/api/v1/insights/downtime?from=2026-10-01T00:00:00Z&to=2026-12-01T00:00:00Z");
        Assert.Equal((HttpStatusCode)422, tooLong.StatusCode);
        Assert.Equal("insight_range_too_long", (await tooLong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}
