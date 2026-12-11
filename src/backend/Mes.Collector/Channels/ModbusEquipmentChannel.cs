using Mes.Collector.Configuration;
using Mes.Equipment.Protocols.Modbus;

namespace Mes.Collector.Channels;

/// <summary>Modbus TCP 채널. 주소는 전부 태그 맵(설정 파일)에서 온다.</summary>
public sealed class ModbusEquipmentChannel : IEquipmentChannel
{
    private readonly TagMap _map;
    private readonly ModbusTcpClient _client;
    private readonly int _blockStart;
    private readonly int _blockCount;

    public ModbusEquipmentChannel(EquipmentEndpoint endpoint, TagMap map)
    {
        EquipmentId = endpoint.Id;
        _map = map;
        _client = new ModbusTcpClient(endpoint.Host, endpoint.Port, endpoint.Unit);
        // 스칼라 태그 전체를 한 번의 블록 읽기로(왕복 1회)
        _blockStart = map.Tags.Values.Min(t => t.Address);
        _blockCount = map.Tags.Values.Max(t => t.Address + t.Words) - _blockStart;
    }

    public string EquipmentId { get; }
    public bool IsConnected => _client.IsConnected;
    public int EventRingSize => _map.EventRingSize;

    public Task ConnectAsync(CancellationToken ct) => _client.ConnectAsync(ct);

    public Task DisconnectAsync() => _client.DisconnectAsync();

    public async Task<EquipmentSnapshot> ReadSnapshotAsync(CancellationToken ct)
    {
        var block = await _client.ReadHoldingAsync(_blockStart, _blockCount, ct);
        double Raw(string name)
        {
            var t = _map[name];
            var o = t.Address - _blockStart;
            if (t.Words == 2) return ((long)block[o] << 16) | block[o + 1];
            return t.Signed ? (short)block[o] : block[o];
        }
        double Val(string name) => Raw(name) / _map[name].Scale;
        double Opt(string name) => _map.Tags.ContainsKey(name) ? Val(name) : 0;

        var sec = (long)Raw(TagNames.EquipTimeSec);
        var ms = (long)Opt(TagNames.EquipTimeMs);
        var setpoints = TagNames.Setpoints.Where(kv => _map.Tags.ContainsKey(kv.Key))
            .ToDictionary(kv => kv.Value, kv => Math.Round(Val(kv.Key), 4));
        var live = new Dictionary<string, double>();
        foreach (var n in new[] { TagNames.LiveV, TagNames.LiveI, TagNames.LiveT, TagNames.Occupied })
            if (_map.Tags.ContainsKey(n)) live[n] = Val(n);
        return new EquipmentSnapshot(
            (int)Raw(TagNames.State), (int)Raw(TagNames.AlarmCode), (long)Raw(TagNames.CycleCounter), (long)Raw(TagNames.EventSeq),
            DateTimeOffset.FromUnixTimeMilliseconds((sec * 1000) + ms),
            (int)Raw(TagNames.TrayId), Raw(TagNames.StartRequest) == 1, (int)Raw(TagNames.StartPermit),
            (int)Raw(TagNames.RecipeNo), (int)Raw(TagNames.RecipeVersion), (int)Raw(TagNames.Heartbeat),
            (long)Raw(TagNames.ResultAck), (int)Raw(TagNames.ResultTray), setpoints, live);
    }

    public async Task<IReadOnlyList<RawPlcEvent>> ReadEventRingAsync(CancellationToken ct)
    {
        var regs = await _client.ReadHoldingAsync(_map.EventRingBase, _map.EventRingSize * _map.EventStride, ct);
        var list = new List<RawPlcEvent>(_map.EventRingSize);
        for (var i = 0; i < _map.EventRingSize; i++)
        {
            var o = i * _map.EventStride;
            var seq = ((long)regs[o] << 16) | regs[o + 1];
            if (seq == 0) continue;
            var t = ((long)regs[o + 5] << 16) | regs[o + 6];
            list.Add(new RawPlcEvent(seq, regs[o + 2], regs[o + 3], regs[o + 4], DateTimeOffset.FromUnixTimeSeconds(t)));
        }
        list.Sort((a, b) => a.Seq.CompareTo(b.Seq));
        return list;
    }

    public async Task<IReadOnlyList<SlotResult>> ReadResultsAsync(CancellationToken ct)
    {
        var regs = await _client.ReadHoldingAsync(_map.ResultBase, _map.ResultSlots * _map.ResultStride, ct);
        var list = new List<SlotResult>(_map.ResultSlots);
        for (var s = 1; s <= _map.ResultSlots; s++)
        {
            var o = (s - 1) * _map.ResultStride;
            var values = new Dictionary<string, double>();
            foreach (var (key, f) in _map.ResultFields)
            {
                var raw = regs[o + f.Address];
                if (raw != 0) values[key] = Math.Round(raw / f.Scale, 6); // 0 = 이 설비가 채우지 않는 필드
            }
            if (values.Count > 0) list.Add(new SlotResult(s, values));
        }
        return list;
    }

    public Task WriteStartPermitAsync(bool allowed, CancellationToken ct) =>
        _client.WriteAsync(_map[TagNames.StartPermit].Address, new[] { (ushort)(allowed ? 1 : 2) }, ct);

    public Task WriteResultAckAsync(long cycle, CancellationToken ct) =>
        _client.WriteAsync(_map[TagNames.ResultAck].Address, new[] { (ushort)(cycle >> 16), (ushort)(cycle & 0xFFFF) }, ct);

    public ValueTask DisposeAsync() => _client.DisposeAsync();
}
