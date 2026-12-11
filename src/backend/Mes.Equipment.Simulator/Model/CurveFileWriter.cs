using System.Globalization;
using System.Text;
using Mes.Domain.Common;

namespace Mes.Equipment.Simulator.Model;

/// <summary>
/// 충방전기 '결과 파일'(22단계). 실제 충방전기(cycler)는 채널별 원시 곡선을 레지스터가 아니라 파일·DB 로 내보내는 경우가 많다.
/// 형식(가상 벤더): 첫 줄 '# key=value;...' 헤더(설비 시계 기준 시작 시각), 이후 slot,elapsed_s,voltage_v,current_a,temp_c,capacity_ah.
/// </summary>
public static class CurveFileWriter
{
    public const string ColumnHeader = "slot,elapsed_s,voltage_v,current_a,temp_c,capacity_ah";

    public static string Write(string directory, int seed, string equipmentId, TrayTruth tray, DateTimeOffset equipmentStart, FormationSetpoints sp, int intervalSeconds)
    {
        Directory.CreateDirectory(directory);
        var name = $"{equipmentId}_{tray.TrayId}_{equipmentStart.ToUnixTimeSeconds()}.csv";
        var path = Path.Combine(directory, name);
        var tmp = path + ".tmp";
        var totalSec = (int)(sp.DurationMin * 60);
        var dischargeHours = 0.32 * totalSec / 3600.0;
        using (var w = new StreamWriter(tmp, false, new UTF8Encoding(false), 1 << 16))
        {
            w.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"# equipment={equipmentId};tray={tray.TrayId};start={equipmentStart.ToUnixTimeSeconds()};interval_s={intervalSeconds};slots={tray.Cells.Count};recipe_duration_min={sp.DurationMin}"));
            w.WriteLine(ColumnHeader);
            var sb = new StringBuilder(64);
            foreach (var cell in tray.Cells)
            {
                var rnd = new SeededRandom(SeededRandom.Derive(seed, $"curve:{tray.TrayId}:{cell.Slot}"));
                var scale = cell.CapacityAh / (sp.DischargeCurrentA * dischargeHours);
                var heatBias = cell.DefectMode == "MICRO_SHORT" ? 2.0 : 0.0;
                double cap = 0;
                for (var t = 0; t <= totalSec; t += intervalSeconds)
                {
                    var p = ChargeCurve.Sample((double)t / totalSec, sp, rnd);
                    if (p.Phase == "CC_DISCHARGE") cap += Math.Abs(p.CurrentA) * intervalSeconds / 3600.0 * scale;
                    sb.Clear();
                    sb.Append(cell.Slot).Append(',').Append(t).Append(',')
                      .Append(p.VoltageV.ToString("F4", CultureInfo.InvariantCulture)).Append(',')
                      .Append(p.CurrentA.ToString("F3", CultureInfo.InvariantCulture)).Append(',')
                      .Append((p.TemperatureC + heatBias).ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                      .Append(cap.ToString("F3", CultureInfo.InvariantCulture));
                    w.WriteLine(sb.ToString());
                }
            }
        }
        File.Move(tmp, path, overwrite: true);
        return path;
    }
}
