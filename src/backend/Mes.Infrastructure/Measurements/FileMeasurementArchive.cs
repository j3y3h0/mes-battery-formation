using System.Globalization;
using System.IO.Compression;
using System.Text;
using Mes.Application.Measurements;
using Mes.Application.Persistence;

namespace Mes.Infrastructure.Measurements;

/// <summary>
/// 원시 측정 보관 파일: {root}/{yyyy}/{MM}/{dd}/{설비}[-partN].csv.gz (gzip CSV).
/// 사람이 열어 볼 수 있고(엑셀·pandas), 오브젝트 스토리지로 옮기기 쉬운 형식을 골랐다(Parquet 등은 의존성 추가라 보류).
/// </summary>
public sealed class FileMeasurementArchive : IMeasurementArchive
{
    private const string Header = "cell_id,equipment_id,at_utc,voltage_v,current_a,temperature_c,capacity_ah";
    private readonly string _root;

    public FileMeasurementArchive(string root) => _root = root;

    public async Task<string> WriteAsync(DateOnly day, string equipmentId, IReadOnlyList<MeasurementPoint> points, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, day.ToString("yyyy", CultureInfo.InvariantCulture), day.ToString("MM", CultureInfo.InvariantCulture), day.ToString("dd", CultureInfo.InvariantCulture))).FullName;
        var path = Path.Combine(dir, $"{equipmentId}.csv.gz");
        for (var part = 2; File.Exists(path); part++) path = Path.Combine(dir, $"{equipmentId}-part{part}.csv.gz");
        var tmp = path + ".tmp";
        await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough))
        await using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        await using (var w = new StreamWriter(gz, new UTF8Encoding(false)))
        {
            await w.WriteLineAsync(Header);
            var sb = new StringBuilder(96);
            foreach (var p in points)
            {
                sb.Clear();
                sb.Append(p.CellId).Append(',').Append(p.EquipmentId).Append(',')
                  .Append(p.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.VoltageV.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.CurrentA.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.TemperatureC.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                  .Append(p.CapacityAh.ToString("R", CultureInfo.InvariantCulture));
                await w.WriteLineAsync(sb.ToString().AsMemory(), ct);
            }
        }
        File.Move(tmp, path);
        return path;
    }

    public async Task<IReadOnlyList<MeasurementPoint>> ReadAsync(string location, CancellationToken ct)
    {
        var list = new List<MeasurementPoint>();
        await using var fs = File.OpenRead(location);
        await using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var r = new StreamReader(gz);
        await r.ReadLineAsync(ct);
        while (await r.ReadLineAsync(ct) is { } line)
        {
            var c = line.Split(',');
            list.Add(new MeasurementPoint
            {
                CellId = c[0], EquipmentId = c[1],
                At = DateTimeOffset.Parse(c[2], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                VoltageV = float.Parse(c[3], CultureInfo.InvariantCulture), CurrentA = float.Parse(c[4], CultureInfo.InvariantCulture),
                TemperatureC = float.Parse(c[5], CultureInfo.InvariantCulture), CapacityAh = float.Parse(c[6], CultureInfo.InvariantCulture),
            });
        }
        return list;
    }
}
