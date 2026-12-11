using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Mes.Contracts;

namespace Mes.Terminal.Presentation.Api;

/// <summary>Mes.Api(/api/v1) HTTP 클라이언트. 오류는 ProblemDetails 의 code 확장 필드로 해석한다(28단계 ProblemMapping).</summary>
public sealed class HttpTerminalApi : ITerminalApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    /// <param name="http">BaseAddress 는 서버 루트(예: http://mes-api:5000/). Timeout 은 호출 쪽에서 정한다.</param>
    public HttpTerminalApi(HttpClient http) => _http = http;

    public TerminalSession? Session { get; private set; }

    public async Task<TerminalSession> LoginAsync(string userId, CancellationToken ct = default)
    {
        var r = await Send<TokenDto>(HttpMethod.Post, "api/v1/auth/token", new { userId }, ct);
        Session = new TerminalSession(r.UserId, r.AccessToken, r.ExpiresAt, r.Permissions);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", r.AccessToken);
        return Session;
    }

    public Task<TerminalVersionCheckDto> CheckVersionAsync(string terminalId, string currentVersion, CancellationToken ct = default) =>
        Send<TerminalVersionCheckDto>(HttpMethod.Get, $"api/v1/terminals/version?terminalId={Uri.EscapeDataString(terminalId)}&current={Uri.EscapeDataString(currentVersion)}", null, ct);

    public Task<TerminalCheckInResponse> CheckInAsync(string terminalId, TerminalCheckInRequest request, CancellationToken ct = default) =>
        Send<TerminalCheckInResponse>(HttpMethod.Post, $"api/v1/terminals/{Uri.EscapeDataString(terminalId)}/check-in", request, ct);

    public Task<StationDto> GetStationAsync(string equipmentId, CancellationToken ct = default) =>
        Send<StationDto>(HttpMethod.Get, $"api/v1/stations/{Uri.EscapeDataString(equipmentId)}", null, ct);

    public Task<StationTrackResult> TrackInAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default) =>
        Send<StationTrackResult>(HttpMethod.Post, $"api/v1/stations/{Uri.EscapeDataString(equipmentId)}/track-in", request, ct);

    public Task<StationTrackResult> TrackOutAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default) =>
        Send<StationTrackResult>(HttpMethod.Post, $"api/v1/stations/{Uri.EscapeDataString(equipmentId)}/track-out", request, ct);

    public Task RecordDowntimeReasonAsync(Guid downtimeId, string reasonCode, CancellationToken ct = default) =>
        Send<JsonElement>(HttpMethod.Post, $"api/v1/downtime/{downtimeId}/reason", new { reasonCode, comment = (string?)null }, ct);

    public Task AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default) =>
        Send<JsonElement>(HttpMethod.Post, $"api/v1/alarms/{alarmId}/ack", null, ct);

    private async Task<T> Send<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);
        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(req, ct);
        }
        catch (HttpRequestException e)
        {
            throw new TerminalApiException(0, TerminalApiException.NetworkCode, "서버에 연결할 수 없습니다.", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new TerminalApiException(0, TerminalApiException.NetworkCode, "서버 응답 시간이 초과되었습니다.", e);
        }
        using (res)
        {
            if (res.IsSuccessStatusCode)
                return (await res.Content.ReadFromJsonAsync<T>(Json, ct))!;
            var (code, message) = await ReadProblem(res, ct);
            throw new TerminalApiException((int)res.StatusCode, code, message);
        }
    }

    private static async Task<(string Code, string Message)> ReadProblem(HttpResponseMessage res, CancellationToken ct)
    {
        var fallback = res.StatusCode switch
        {
            System.Net.HttpStatusCode.Unauthorized => "unauthorized",
            System.Net.HttpStatusCode.Forbidden => "forbidden",
            System.Net.HttpStatusCode.NotFound => "not_found",
            _ => $"http_{(int)res.StatusCode}",
        };
        try
        {
            var doc = await res.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            var code = doc.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : fallback;
            var msg = doc.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()!
                : doc.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : res.ReasonPhrase ?? fallback;
            return (code, msg);
        }
        catch (JsonException)
        {
            return (fallback, res.ReasonPhrase ?? fallback);
        }
    }

    private sealed record TokenDto(string AccessToken, DateTimeOffset ExpiresAt, string UserId, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions);
}
