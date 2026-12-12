using System.Net;
using System.Net.Http.Json;
using Mes.Contracts;

namespace Mes.Collector.MesApi;

/// <summary>MES 호출 추상화. 운영은 HTTP, 테스트는 인프로세스(유스케이스 직접 호출).</summary>
public interface IMesGateway
{
    Task<EquipmentEventResult> SendEventAsync(EquipmentEventDto e, CancellationToken ct);
    Task<StartPermitResponse> RequestStartPermitAsync(StartPermitRequest req, CancellationToken ct);
    Task<MeasurementBatchResult> SendMeasurementsAsync(MeasurementBatchDto batch, CancellationToken ct);
}

/// <summary>MES 가 요청을 거절(4xx)한 경우 — 재시도해도 같은 결과라 실패 큐로 보낸다(20단계).</summary>
public sealed class MesRejectedException : Exception
{
    public MesRejectedException(int status, string detail) : base($"MES 거절 {status}: {detail}") => Status = status;
    public int Status { get; }
}

public sealed class HttpMesGateway : IMesGateway
{
    private readonly HttpClient _http;

    public HttpMesGateway(HttpClient http) => _http = http;

    public async Task<EquipmentEventResult> SendEventAsync(EquipmentEventDto e, CancellationToken ct)
    {
        using var resp = await _http.PostAsJsonAsync(EquipmentRoutes.Events, e, ct);
        await EnsureOk(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<EquipmentEventResult>(ct))!;
    }

    public async Task<StartPermitResponse> RequestStartPermitAsync(StartPermitRequest req, CancellationToken ct)
    {
        using var resp = await _http.PostAsJsonAsync(EquipmentRoutes.StartPermit, req, ct);
        if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict)
        {
            // 등록되지 않은 트레이 등: 시작하면 안 되므로 '거부'로 바꿔 설비에 알린다(fail-safe)
            var detail = await resp.Content.ReadAsStringAsync(ct);
            return new StartPermitResponse(false, new[] { $"MES {(int)resp.StatusCode}: {detail}" }, null);
        }
        await EnsureOk(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<StartPermitResponse>(ct))!;
    }

    public async Task<MeasurementBatchResult> SendMeasurementsAsync(MeasurementBatchDto batch, CancellationToken ct)
    {
        using var resp = await _http.PostAsJsonAsync(EquipmentRoutes.Measurements, batch, ct);
        await EnsureOk(resp, ct);
        return (await resp.Content.ReadFromJsonAsync<MeasurementBatchResult>(ct))!;
    }

    /// <summary>하트비트(report §5-4). 인터페이스에 넣지 않음 — 이벤트 전송 경로(버퍼·재시도)와 무관한 부가 정보라, 실패해도 버리고 다음 주기에 다시 보낸다.</summary>
    public async Task SendHeartbeatAsync(CollectorHeartbeatDto hb, CancellationToken ct)
    {
        using var resp = await _http.PostAsJsonAsync(EquipmentRoutes.Heartbeat, hb, ct);
        await EnsureOk(resp, ct);
    }

    private static async Task EnsureOk(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        var body = await resp.Content.ReadAsStringAsync(ct);
        if ((int)resp.StatusCode is >= 400 and < 500 and not 408 and not 429)
            throw new MesRejectedException((int)resp.StatusCode, body);
        throw new HttpRequestException($"MES {(int)resp.StatusCode}: {body}", null, resp.StatusCode);
    }
}
