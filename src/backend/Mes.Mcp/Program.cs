using System.Net.Http.Headers;
using Mes.Domain.Common;
using Mes.Mcp;
using ModelContextProtocol.Server;

// MES 조회용 MCP 서버(stdio, TODO B-3). 표준 출력은 MCP 프로토콜 전용이라 안내·오류는 표준 오류로만 쓴다.
// 환경변수: MES_MCP_TOKEN(필수, 데모 로그인 readOnly=true 토큰), MES_API_URL(기본 http://localhost:5000).
var token = Environment.GetEnvironmentVariable("MES_MCP_TOKEN");
var access = McpAccess.Check(token, new SystemClock().UtcNow);
if (!access.Ok)
{
    await Console.Error.WriteLineAsync($"[mes-mcp] 시작 거부 {access.Code}: {access.Message}");
    return 2;
}

var baseUrl = Environment.GetEnvironmentVariable("MES_API_URL") is { Length: > 0 } u ? u : "http://localhost:5000";
using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

var api = new HttpMesReadApi(http);
var options = MesMcpServer.Options(api);
await Console.Error.WriteLineAsync($"[mes-mcp] {access.UserId}({string.Join(",", access.Roles)}) 읽기 전용, API {baseUrl}, 만료 {access.ExpiresAt:O}");
await using var server = McpServer.Create(new StdioServerTransport(options), options);
await server.RunAsync();
return 0;
