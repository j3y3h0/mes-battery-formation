using System.Text;

namespace Mes.Collector.Reliability;

/// <summary>
/// 수집기 운영 명령(33단계 RUNBOOK). 실행 중인 수집기와 같은 버퍼 폴더를 본다.
/// - status: 대기·실패 큐 건수와 실패 사유(설비·종류·시각), 체크포인트
/// - requeue-dead: 원인을 고친 뒤 실패 큐를 본 큐 맨 뒤로(실행 중인 수집기는 멈추고 실행 — 버퍼 순번 충돌 방지)
/// </summary>
public static class CollectorOps
{
    /// <summary>체크포인트 위치: 버퍼 폴더 아래 state/(버퍼 큐 파일과 섞이지 않게 — 34단계 결함 수정).</summary>
    public static string CheckpointPath(string bufferDir) => Path.Combine(bufferDir, "state", "checkpoint.json");

    public static string Status(DiskBufferSink buffer, string bufferDir, int maxDead = 20)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        var sb = new StringBuilder();
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"buffer={Path.GetFullPath(bufferDir)} pending={buffer.Pending} dead={buffer.DeadLetters}\n");
        var dead = buffer.ListDeadLetters();
        foreach (var d in dead.Take(maxDead))
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"  dead {d.File} {d.Event.EquipmentId} {d.Event.Type} {d.Event.OccurredAt:O} key={d.Event.IdempotencyKey} error={OneLine(d.Error)}\n");
        if (dead.Count > maxDead) sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"  … 외 {dead.Count - maxDead}건\n");
        var cp = CheckpointPath(bufferDir);
        sb.Append("checkpoint=").Append(File.Exists(cp) ? OneLine(File.ReadAllText(cp)) : "(없음)").Append('\n');
        return sb.ToString();
    }

    private static string OneLine(string s) => s.ReplaceLineEndings(" ").Trim();
}
