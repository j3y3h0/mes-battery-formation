using System.Globalization;
using Mes.Collector.Agent;
using Mes.Collector.MesApi;
using Mes.Contracts;

namespace Mes.Collector.Measurements;

public sealed record CurveIngestResult(int Files, int Batches, long Points, int Failed);

/// <summary>
/// 충방전기 결과 파일 수집(22단계). 파일을 스트리밍으로 읽어 BatchSize 단위로 MES 에 올린다(메모리 일정).
///  - BatchId = {파일명}#{순번} → 도중에 죽어 처음부터 다시 보내도 MES 가 중복을 거른다.
///  - 다 보내면 processed/ 로, MES 가 거절(트레이 모름 등)하면 failed/ 로 옮긴다(+ .error).
///  - 시각: 파일 헤더의 시작 시각은 설비 시계 → 같은 설비 에이전트의 시계 보정값을 적용.
/// </summary>
public sealed class CurveFileIngestor
{
    private readonly string _dir;
    private readonly IMesGateway _mes;
    private readonly int _batchSize;
    private readonly Func<string, ClockSync?> _clockFor;

    public CurveFileIngestor(string directory, IMesGateway mes, int batchSize = 5000, Func<string, ClockSync?>? clockFor = null)
    {
        _dir = directory;
        _mes = mes;
        _batchSize = batchSize;
        _clockFor = clockFor ?? (_ => null);
    }

    public async Task<CurveIngestResult> ProcessPendingAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_dir)) return new(0, 0, 0, 0);
        int files = 0, batches = 0, failed = 0;
        long points = 0;
        foreach (var file in Directory.GetFiles(_dir, "*.csv").Order(StringComparer.Ordinal))
        {
            try
            {
                var (b, p) = await ProcessFileAsync(file, ct);
                batches += b;
                points += p;
                files++;
                Move(file, "processed");
            }
            catch (MesRejectedException ex)
            {
                failed++;
                var target = Move(file, "failed");
                await File.WriteAllTextAsync(target + ".error", ex.Message, ct);
            }
            catch (Exception ex) when (EquipmentAgent.IsTransient(ex))
            {
                break; // MES 장애: 다음 주기에 이 파일부터 다시(보낸 배치는 중복 처리됨)
            }
        }
        return new(files, batches, points, failed);
    }

    private async Task<(int Batches, long Points)> ProcessFileAsync(string file, CancellationToken ct)
    {
        using var r = new StreamReader(file);
        var header = ParseHeader(await r.ReadLineAsync(ct) ?? throw new InvalidDataException($"{file}: 빈 파일"));
        await r.ReadLineAsync(ct); // 컬럼 헤더
        var eq = header["equipment"];
        var tray = header["tray"];
        var start = DateTimeOffset.FromUnixTimeSeconds(long.Parse(header["start"], CultureInfo.InvariantCulture));
        var corrected = _clockFor(eq)?.Correct(start) ?? start;
        var name = Path.GetFileName(file);
        var buf = new List<MeasurementPointDto>(_batchSize);
        int batches = 0;
        long points = 0;
        while (await r.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0) continue;
            var c = line.Split(',');
            buf.Add(new MeasurementPointDto(
                int.Parse(c[0], CultureInfo.InvariantCulture),
                corrected.AddSeconds(int.Parse(c[1], CultureInfo.InvariantCulture)),
                float.Parse(c[2], CultureInfo.InvariantCulture), float.Parse(c[3], CultureInfo.InvariantCulture),
                float.Parse(c[4], CultureInfo.InvariantCulture), float.Parse(c[5], CultureInfo.InvariantCulture)));
            if (buf.Count == _batchSize)
            {
                await _mes.SendMeasurementsAsync(new MeasurementBatchDto($"{name}#{batches + 1}", eq, tray, buf.ToList()), ct);
                batches++;
                points += buf.Count;
                buf.Clear();
            }
        }
        if (buf.Count > 0)
        {
            await _mes.SendMeasurementsAsync(new MeasurementBatchDto($"{name}#{batches + 1}", eq, tray, buf.ToList()), ct);
            batches++;
            points += buf.Count;
        }
        return (batches, points);
    }

    private static Dictionary<string, string> ParseHeader(string line)
    {
        if (!line.StartsWith('#')) throw new InvalidDataException("결과 파일 헤더가 없습니다.");
        return line[1..].Trim().Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(kv => kv.Split('=', 2)).ToDictionary(kv => kv[0].Trim(), kv => kv[1].Trim(), StringComparer.OrdinalIgnoreCase);
    }

    private string Move(string file, string sub)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_dir, sub)).FullName;
        var target = Path.Combine(dir, Path.GetFileName(file));
        File.Move(file, target, overwrite: true);
        return target;
    }
}
