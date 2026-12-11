using System.Globalization;
using Mes.Collector.Configuration;
using Mes.Equipment.OpcUa;

namespace Mes.Collector.Channels;

/// <summary>
/// OPC UA 채널(21단계). 태그 이름은 Modbus 와 같은 태그 맵을 쓰고, 값은 서버가 공학 단위로 준다(스케일 불필요).
/// 같은 시나리오에서 Modbus 채널과 같은 스냅샷·이벤트·결과를 내야 한다(ProtocolEquivalenceTests).
/// </summary>
public sealed class OpcUaEquipmentChannel : IEquipmentChannel
{
    private readonly TagMap _map;
    private readonly OpcUaTagClient _client;
    private readonly string[] _scalarNames;
    private readonly string[] _scalarNodes;

    public OpcUaEquipmentChannel(EquipmentEndpoint endpoint, TagMap map, string pkiRoot)
    {
        EquipmentId = endpoint.Id;
        _map = map;
        _client = new OpcUaTagClient(endpoint.Endpoint ?? throw new InvalidDataException($"{endpoint.Id}: OPC UA endpoint 가 없습니다."), pkiRoot);
        _scalarNames = map.Tags.Keys.ToArray();
        _scalarNodes = _scalarNames.Select(n => PlcNodeLayout.NodeName(endpoint.Id, n)).ToArray();
    }

    public string EquipmentId { get; }
    public bool IsConnected => _client.IsConnected;
    public int EventRingSize => _map.EventRingSize;

    public Task ConnectAsync(CancellationToken ct) => _client.ConnectAsync(ct);

    public Task DisconnectAsync() => _client.DisconnectAsync();

    public async Task<EquipmentSnapshot> ReadSnapshotAsync(CancellationToken ct)
    {
        var values = await _client.ReadAsync(_scalarNodes, ct);
        var v = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _scalarNames.Length; i++) v[_scalarNames[i]] = Convert.ToDouble(values[i], CultureInfo.InvariantCulture);
        double Get(string n) => v.TryGetValue(n, out var x) ? x : 0;
        var setpoints = TagNames.Setpoints.Where(kv => v.ContainsKey(kv.Key)).ToDictionary(kv => kv.Value, kv => Math.Round(v[kv.Key], 4));
        var live = new Dictionary<string, double>();
        foreach (var n in new[] { TagNames.LiveV, TagNames.LiveI, TagNames.LiveT, TagNames.Occupied })
            if (v.ContainsKey(n)) live[n] = v[n];
        var sec = (long)Get(TagNames.EquipTimeSec);
        var ms = (long)Get(TagNames.EquipTimeMs);
        return new EquipmentSnapshot(
            (int)Get(TagNames.State), (int)Get(TagNames.AlarmCode), (long)Get(TagNames.CycleCounter), (long)Get(TagNames.EventSeq),
            DateTimeOffset.FromUnixTimeMilliseconds((sec * 1000) + ms),
            (int)Get(TagNames.TrayId), Get(TagNames.StartRequest) == 1, (int)Get(TagNames.StartPermit),
            (int)Get(TagNames.RecipeNo), (int)Get(TagNames.RecipeVersion), (int)Get(TagNames.Heartbeat),
            (long)Get(TagNames.ResultAck), (int)Get(TagNames.ResultTray), setpoints, live);
    }

    public async Task<IReadOnlyList<RawPlcEvent>> ReadEventRingAsync(CancellationToken ct)
    {
        var raw = (int[])(await _client.ReadAsync(new[] { PlcNodeLayout.NodeName(EquipmentId, PlcNodeLayout.EventRing) }, ct))[0]!;
        var list = new List<RawPlcEvent>(_map.EventRingSize);
        for (var i = 0; i < _map.EventRingSize; i++)
        {
            var o = i * _map.EventStride;
            var seq = ((long)raw[o] << 16) | (uint)raw[o + 1];
            if (seq == 0) continue;
            var t = ((long)raw[o + 5] << 16) | (uint)raw[o + 6];
            list.Add(new RawPlcEvent(seq, raw[o + 2], raw[o + 3], raw[o + 4], DateTimeOffset.FromUnixTimeSeconds(t)));
        }
        list.Sort((a, b) => a.Seq.CompareTo(b.Seq));
        return list;
    }

    public async Task<IReadOnlyList<SlotResult>> ReadResultsAsync(CancellationToken ct)
    {
        var arr = (double[])(await _client.ReadAsync(new[] { PlcNodeLayout.NodeName(EquipmentId, PlcNodeLayout.Results) }, ct))[0]!;
        var list = new List<SlotResult>(_map.ResultSlots);
        for (var s = 1; s <= _map.ResultSlots; s++)
        {
            var o = (s - 1) * _map.ResultStride;
            var values = new Dictionary<string, double>();
            foreach (var (key, f) in _map.ResultFields)
            {
                var x = arr[o + f.Address];
                if (x != 0) values[key] = Math.Round(x, 6);
            }
            if (values.Count > 0) list.Add(new SlotResult(s, values));
        }
        return list;
    }

    public Task WriteStartPermitAsync(bool allowed, CancellationToken ct) =>
        _client.WriteAsync(PlcNodeLayout.NodeName(EquipmentId, TagNames.StartPermit), allowed ? 1 : 2, ct);

    public Task WriteResultAckAsync(long cycle, CancellationToken ct) =>
        _client.WriteAsync(PlcNodeLayout.NodeName(EquipmentId, TagNames.ResultAck), cycle, ct);

    public ValueTask DisposeAsync() => _client.DisposeAsync();
}
