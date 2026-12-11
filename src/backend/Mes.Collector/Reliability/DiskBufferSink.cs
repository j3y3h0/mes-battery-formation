using System.Text.Json;
using Mes.Collector.Agent;
using Mes.Collector.MesApi;
using Mes.Contracts;

namespace Mes.Collector.Reliability;

public sealed record BufferOptions
{
    /// <summary>버퍼 상한(건). 넘으면 수락 거부 → 수집기가 ACK 를 멈춰 설비 쪽으로 배압.</summary>
    public int MaxPending { get; init; } = 100_000;
    /// <summary>파일을 디스크에 강제로 내려쓴다(fsync). 끄면 빠르지만 정전 시 최근 이벤트 유실 가능.</summary>
    public bool Durable { get; init; } = true;
    /// <summary>테스트용: 전송 성공 직후, 파일 삭제 전에 '크래시'.</summary>
    public bool SimulateCrashAfterSend { get; init; }
}

public sealed class BufferFullException : Exception
{
    public BufferFullException(int pending) : base($"수집기 버퍼가 가득 찼습니다({pending}건).") { }
}

public sealed class SimulatedCrashException : Exception
{
    public SimulatedCrashException() : base("테스트용 크래시") { }
}

public sealed record DeadLetter(string File, EquipmentEventDto Event, string Error);

/// <summary>
/// 디스크 버퍼(store-and-forward, 20단계). 이벤트 1건 = 파일 1개(순번 이름).
///  - 수락: 임시 파일에 쓰고 fsync 후 원자적 rename → 반쯤 쓰인 파일은 *.tmp 로 남아 무시된다.
///  - 전송: 순번 순서대로, 일시 장애면 그 자리에서 멈춤(순서 보장), MES 거절(4xx)이면 dead/ 로 옮기고 계속.
///  - 전송 성공 후 삭제 전에 죽으면 재시작 후 다시 보낸다(at-least-once) → MES 멱등 키가 중복을 거른다.
/// </summary>
public sealed class DiskBufferSink : IEventSink
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir;
    private readonly string _deadDir;
    private readonly IMesGateway _mes;
    private readonly BufferOptions _options;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _drain = new(1, 1);
    private long _next;
    private int _pending;
    private int _dead;
    private long _rejected;

    public DiskBufferSink(string directory, IMesGateway mes, BufferOptions options)
    {
        _dir = Directory.CreateDirectory(directory).FullName;
        _deadDir = Directory.CreateDirectory(Path.Combine(_dir, "dead")).FullName;
        _mes = mes;
        _options = options;
        var files = QueueFiles();
        _pending = files.Count;
        _next = files.Count == 0 ? 1 : SeqOf(files[^1]) + 1;
        _dead = Directory.GetFiles(_deadDir, "*.json").Count(IsQueueFile);
    }

    /// <summary>
    /// 원자적 rename 전에 죽었거나 쓰기가 실패해 남은 임시 파일 정리(디스크 부족 장애 뒤 공간 회수). 지운 개수.
    /// 버퍼 잠금(<see cref="CollectorOps.TryLockBuffer"/>)을 쥔 쪽만 호출 — 잠금 없이 여는 --status 가 실행 중 수집기의 쓰는 중 파일을 지우지 않게.
    /// </summary>
    public int RemoveStaleTempFiles()
    {
        var n = 0;
        foreach (var tmp in Directory.GetFiles(_dir, "*.json.tmp"))
            if (TryDelete(tmp)) n++;
        return n;
    }

    public int Pending => Volatile.Read(ref _pending);
    public int DeadLetters => Volatile.Read(ref _dead);
    public long Rejected => Interlocked.Read(ref _rejected);
    public long Sent { get; private set; }

    /// <summary>가장 오래된 미전송 이벤트의 대기 시간 계산용(지표).</summary>
    public DateTimeOffset? OldestPendingAt()
    {
        var f = QueueFiles().FirstOrDefault();
        return f is null ? null : Read(f)?.OccurredAt;
    }

    public Task SubmitAsync(EquipmentEventDto e, CancellationToken ct)
    {
        string path;
        lock (_gate)
        {
            if (_pending >= _options.MaxPending)
            {
                _rejected++;
                throw new BufferFullException(_pending);
            }
            path = Path.Combine(_dir, $"{_next++:D12}.json");
            _pending++;
        }
        try
        {
            WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(e, Json));
        }
        catch
        {
            Interlocked.Decrement(ref _pending);
            throw;
        }
        return Task.CompletedTask;
    }

    /// <summary>버퍼를 MES 로 보낸다. 보낸 건수를 돌려준다(일시 장애면 거기서 멈춤).</summary>
    public async Task<int> DrainAsync(CancellationToken ct, int max = int.MaxValue)
    {
        await _drain.WaitAsync(ct);
        try
        {
            var sent = 0;
            foreach (var file in QueueFiles())
            {
                if (sent >= max) break;
                var evt = Read(file);
                if (evt is null)
                {
                    MoveToDead(file, "손상된 버퍼 파일(역직렬화 실패)");
                    continue;
                }
                try
                {
                    await _mes.SendEventAsync(evt, ct);
                }
                catch (MesRejectedException ex)
                {
                    MoveToDead(file, ex.Message);
                    continue;
                }
                catch (Exception ex) when (EquipmentAgent.IsTransient(ex))
                {
                    break;
                }
                if (_options.SimulateCrashAfterSend) throw new SimulatedCrashException();
                File.Delete(file);
                Interlocked.Decrement(ref _pending);
                Sent++;
                sent++;
            }
            return sent;
        }
        finally
        {
            _drain.Release();
        }
    }

    public IReadOnlyList<DeadLetter> ListDeadLetters() =>
        Directory.GetFiles(_deadDir, "*.json").Where(IsQueueFile).Order(StringComparer.Ordinal)
            .Select(f => new DeadLetter(Path.GetFileName(f), Read(f)!, File.Exists(f + ".error") ? File.ReadAllText(f + ".error") : ""))
            .Where(d => d.Event is not null)
            .ToList();

    /// <summary>실패 큐 → 본 큐 맨 뒤로(원인 수정 후 재처리).</summary>
    public async Task<int> RequeueDeadLettersAsync(CancellationToken ct)
    {
        await _drain.WaitAsync(ct);
        try
        {
            var n = 0;
            foreach (var f in Directory.GetFiles(_deadDir, "*.json").Where(IsQueueFile).Order(StringComparer.Ordinal))
            {
                string target;
                lock (_gate)
                {
                    target = Path.Combine(_dir, $"{_next++:D12}.json");
                    _pending++;
                }
                File.Move(f, target);
                if (File.Exists(f + ".error")) File.Delete(f + ".error");
                Interlocked.Decrement(ref _dead);
                n++;
            }
            return n;
        }
        finally
        {
            _drain.Release();
        }
    }

    private void MoveToDead(string file, string error)
    {
        var target = Path.Combine(_deadDir, Path.GetFileName(file));
        File.WriteAllText(target + ".error", error);
        File.Move(file, target, overwrite: true);
        Interlocked.Decrement(ref _pending);
        Interlocked.Increment(ref _dead);
    }

    /// <summary>큐 파일 = 12자리 순번.json 만. 같은 폴더의 다른 파일(체크포인트 등)은 이벤트가 아니다(34단계 결함 수정).</summary>
    private List<string> QueueFiles() =>
        Directory.GetFiles(_dir, "*.json").Where(IsQueueFile).Order(StringComparer.Ordinal).ToList();

    private static bool IsQueueFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Length == 12 && name.All(char.IsAsciiDigit);
    }

    private static long SeqOf(string file) => long.Parse(Path.GetFileNameWithoutExtension(file), System.Globalization.CultureInfo.InvariantCulture);

    private static EquipmentEventDto? Read(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<EquipmentEventDto>(File.ReadAllBytes(file), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void WriteAtomic(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096,
                       _options.Durable ? FileOptions.WriteThrough : FileOptions.None))
            {
                fs.Write(bytes);
                if (_options.Durable) fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: false);
        }
        catch (IOException)
        {
            _ = TryDelete(tmp); // 디스크 부족이면 쓰다 만 파일이 남은 공간을 더 잡아먹지 않게
            throw;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // 정리는 최선 노력: 다음 시작 때 다시 시도
        }
    }
}
