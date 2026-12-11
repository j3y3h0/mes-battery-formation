using System.Net;
using System.Net.Http.Json;
using Mes.Application.Integration;
using Mes.Contracts;

namespace Mes.Infrastructure.Integration;

/// <summary>
/// ERP REST 클라이언트(26단계). 상태 코드 해석:
///  200 → ErpAck(ACCEPTED/DUPLICATE/STALE), 422 → ErpAck(REJECTED, 업무 거절),
///  5xx·408·429·연결 실패·타임아웃 → ErpUnavailableException(재시도 대상), 그 밖의 4xx → 계약 위반(예외 그대로, 실패 큐).
/// </summary>
public sealed class HttpErpClient : IErpClient
{
    private readonly HttpClient _http;

    public HttpErpClient(HttpClient http) => _http = http;

    public Task<ErpWorkOrderPage> GetWorkOrdersAsync(long cursor, CancellationToken ct = default) =>
        Call(async () => (await _http.GetFromJsonAsync<ErpWorkOrderPage>($"erp/v1/work-orders?cursor={cursor}", ct))!);

    public Task<ErpAck> SendProductionReportAsync(ErpProductionReportDto report, CancellationToken ct = default) =>
        PostAck("erp/v1/production-reports", report, ct);

    public Task<ErpAck> SendInventoryMovementAsync(ErpInventoryMovementDto movement, CancellationToken ct = default) =>
        PostAck("erp/v1/inventory-movements", movement, ct);

    public Task<IReadOnlyList<ErpStockDto>> GetStockAsync(string? itemCode, CancellationToken ct = default) =>
        Call(async () => (IReadOnlyList<ErpStockDto>)(await _http.GetFromJsonAsync<List<ErpStockDto>>(
            itemCode is null ? "erp/v1/stock" : $"erp/v1/stock?item={Uri.EscapeDataString(itemCode)}", ct))!);

    private Task<ErpAck> PostAck<T>(string path, T body, CancellationToken ct) => Call(async () =>
    {
        using var res = await _http.PostAsJsonAsync(path, body, ct);
        if (res.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity)
            return (await res.Content.ReadFromJsonAsync<ErpAck>(ct))!;
        res.EnsureSuccessStatusCode();
        throw new HttpRequestException($"예상하지 못한 응답 {(int)res.StatusCode}", null, res.StatusCode);
    });

    private static async Task<T> Call<T>(Func<Task<T>> f)
    {
        try
        {
            return await f();
        }
        catch (HttpRequestException e) when (e.StatusCode is null || (int)e.StatusCode >= 500 || e.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
        {
            throw new ErpUnavailableException($"ERP 일시 장애: {e.StatusCode?.ToString() ?? e.Message}", e);
        }
        catch (TaskCanceledException e) when (!e.CancellationToken.IsCancellationRequested)
        {
            throw new ErpUnavailableException("ERP 응답 시간 초과", e);
        }
    }
}
