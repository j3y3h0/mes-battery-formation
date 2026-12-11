namespace Mes.Collector.Channels;

/// <summary>
/// 설비 통신 추상화(19단계). Modbus·OPC UA 등 프로토콜과 무관하게 수집기 로직(이벤트 해석·핸드셰이크)이 같게 동작한다.
/// 21단계에서 OPC UA 채널이 같은 결과를 내는지 같은 시나리오 테스트로 확인한다.
/// </summary>
public interface IEquipmentChannel : IAsyncDisposable
{
    string EquipmentId { get; }
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken ct);
    Task DisconnectAsync();
    Task<EquipmentSnapshot> ReadSnapshotAsync(CancellationToken ct);
    /// <summary>링버퍼 전체를 읽어 seq 순으로 돌려준다(빈 칸 제외).</summary>
    Task<IReadOnlyList<RawPlcEvent>> ReadEventRingAsync(CancellationToken ct);
    Task<IReadOnlyList<SlotResult>> ReadResultsAsync(CancellationToken ct);
    Task WriteStartPermitAsync(bool allowed, CancellationToken ct);
    Task WriteResultAckAsync(long cycle, CancellationToken ct);
    /// <summary>링버퍼 칸 수(유실 판단용).</summary>
    int EventRingSize { get; }
}

public sealed record EquipmentSnapshot(
    int State,
    int AlarmNo,
    long CycleCounter,
    long EventSeq,
    DateTimeOffset EquipmentTime,
    int TrayNo,
    bool StartRequested,
    int StartPermit,
    int RecipeNo,
    int RecipeVersion,
    int Heartbeat,
    long ResultAck,
    int ResultTrayNo,
    IReadOnlyDictionary<string, double> Setpoints,
    IReadOnlyDictionary<string, double> Live);

public sealed record RawPlcEvent(long Seq, int Type, int TrayNo, int Arg, DateTimeOffset EquipmentTime);

public sealed record SlotResult(int Slot, IReadOnlyDictionary<string, double> Values);
