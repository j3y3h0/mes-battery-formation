using Mes.Application.Abstractions;
using Microsoft.AspNetCore.SignalR;

namespace Mes.Api.Realtime;

/// <summary>현황판 실시간 허브. 서버 → 클라이언트 푸시만(클라이언트 호출 메서드 없음). 인증 필수.</summary>
public sealed class ShopfloorHub : Hub
{
    public const string Path = "/hubs/shopfloor";
}

/// <summary>도메인 이벤트 → SignalR. 이벤트 이름은 웹 클라이언트(29단계)와의 계약.</summary>
public sealed class SignalRNotifier : IRealtimeNotifier
{
    public const string EquipmentStatusChangedEvent = "equipmentStatusChanged";
    public const string AlarmRaisedEvent = "alarmRaised";
    public const string ProductionUpdatedEvent = "productionUpdated";
    public const string DowntimeReasonRequestedEvent = "downtimeReasonRequested";
    private readonly IHubContext<ShopfloorHub> _hub;
    public SignalRNotifier(IHubContext<ShopfloorHub> hub) => _hub = hub;

    public Task EquipmentStatusChanged(string equipmentId, string state, DateTimeOffset since, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync(EquipmentStatusChangedEvent, new { equipmentId, state, since }, ct);

    public Task AlarmRaised(Guid alarmId, string equipmentId, string code, string severity, string description, DateTimeOffset at, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync(AlarmRaisedEvent, new { alarmId, equipmentId, code, severity, description, at }, ct);

    public Task ProductionUpdated(string equipmentId, int total, int good, DateTimeOffset at, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync(ProductionUpdatedEvent, new { equipmentId, total, good, at }, ct);

    public Task DowntimeReasonRequested(Guid downtimeId, string equipmentId, DateTimeOffset dueAt, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync(DowntimeReasonRequestedEvent, new { downtimeId, equipmentId, dueAt }, ct);
}
