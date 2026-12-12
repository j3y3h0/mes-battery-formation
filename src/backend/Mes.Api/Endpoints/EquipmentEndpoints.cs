using Mes.Api.Security;
using Mes.Application.Measurements;
using Mes.Application.Monitoring;
using Mes.Application.Shopfloor;
using Mes.Contracts;

namespace Mes.Api.Endpoints;

/// <summary>수집기(EAP) 전용 경로. 경로 상수는 Mes.Contracts.EquipmentRoutes 를 수집기와 공유한다.</summary>
public static class EquipmentEndpoints
{
    public static void MapEquipmentIngress(this IEndpointRouteBuilder app)
    {
        app.MapPost("/" + EquipmentRoutes.Events, (EquipmentEventDto e, EquipmentEventService s, CancellationToken ct) => s.HandleAsync(e, ct))
            .RequireAuthorization(AuthSetup.EquipmentPolicy).WithTags("설비 수집");
        app.MapPost("/" + EquipmentRoutes.StartPermit, (StartPermitRequest r, EquipmentEventService s, CancellationToken ct) => s.StartPermitAsync(r, ct))
            .RequireAuthorization(AuthSetup.EquipmentPolicy).WithTags("설비 수집");
        app.MapPost("/" + EquipmentRoutes.Heartbeat, async (CollectorHeartbeatDto hb, CollectorHeartbeatService s, CancellationToken ct) =>
            {
                await s.RecordAsync(hb, ct);
                return Results.NoContent();
            })
            .RequireAuthorization(AuthSetup.EquipmentPolicy).WithTags("설비 수집");
        app.MapPost("/" + EquipmentRoutes.Measurements, (MeasurementBatchDto b, MeasurementIngestService s, CancellationToken ct) => s.IngestAsync(b, ct))
            .RequireAuthorization(AuthSetup.EquipmentPolicy).WithTags("설비 수집");
    }
}
