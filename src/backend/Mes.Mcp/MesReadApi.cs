using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol;

namespace Mes.Mcp;

/// <summary>
/// MES REST API 조회 창구. 메서드가 GET 하나뿐이다 — MCP 서버에는 쓰기 요청을 만들 코드 경로 자체가 없다
/// (아키텍처 테스트가 Mes.Mcp 소스에서 GET 외 HTTP 메서드 호출을 금지).
/// </summary>
public interface IMesReadApi
{
    /// <summary>pathAndQuery 예: <c>/api/v1/oee/current</c>. 4xx/5xx 는 ProblemDetails 의 code 를 담은 <see cref="McpException"/>.</summary>
    Task<JsonElement> GetAsync(string pathAndQuery, CancellationToken ct = default);
}

public sealed class HttpMesReadApi(HttpClient http) : IMesReadApi
{
    public async Task<JsonElement> GetAsync(string pathAndQuery, CancellationToken ct = default)
    {
        using var res = await http.GetAsync(new Uri(pathAndQuery, UriKind.Relative), ct).ConfigureAwait(false);
        if (res.IsSuccessStatusCode) return await res.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
        string? code = null, detail = null;
        try
        {
            var p = await res.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
            code = p.TryGetProperty("code", out var c) ? c.GetString() : null;
            detail = p.TryGetProperty("detail", out var d) ? d.GetString() : null;
        }
        catch (JsonException)
        {
            // 본문이 ProblemDetails 가 아니면 상태 코드만
        }
        throw new McpException($"MES API {(int)res.StatusCode} {code ?? res.ReasonPhrase}: {detail ?? pathAndQuery}");
    }
}
