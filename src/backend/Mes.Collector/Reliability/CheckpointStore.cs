using System.Text.Json;

namespace Mes.Collector.Reliability;

/// <summary>설비별 마지막 처리 이벤트 seq 저장(재시작 시 이어 읽기).</summary>
public interface ICheckpointStore
{
    long? Load(string equipmentId);
    void Save(string equipmentId, long lastSeq);
}

/// <summary>JSON 파일 1개에 설비별 seq. 원자적 교체(임시 파일 → rename).</summary>
public sealed class FileCheckpointStore : ICheckpointStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _values;

    public FileCheckpointStore(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _values = File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(path)) ?? new()
            : new();
    }

    public long? Load(string equipmentId)
    {
        lock (_gate) return _values.TryGetValue(equipmentId, out var v) ? v : null;
    }

    public void Save(string equipmentId, long lastSeq)
    {
        lock (_gate)
        {
            if (_values.TryGetValue(equipmentId, out var cur) && cur == lastSeq) return;
            _values[equipmentId] = lastSeq;
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_values));
            File.Move(tmp, _path, overwrite: true);
        }
    }
}
