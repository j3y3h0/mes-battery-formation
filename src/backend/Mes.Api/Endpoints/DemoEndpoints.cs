using Mes.Api.Security;

namespace Mes.Api.Endpoints;

public static class DemoEndpoints
{
    /// <summary>로그인 화면이 '게스트로 둘러보기'를 보여 줄지 정한다(익명).</summary>
    public static void MapDemo(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/v1/demo/mode", (DemoModeOptions o) => new DemoModeResponse(o.ReadOnly, o.GuestUserId))
            .AllowAnonymous().WithTags("데모");
}

public sealed record DemoModeResponse(bool ReadOnly, string GuestUserId);
