using System.Text;

namespace Mes.Collector.Reliability;

/// <summary>
/// 수집기 운영 명령(33단계 RUNBOOK). 실행 중인 수집기와 같은 버퍼 폴더를 본다.
/// - status: 대기·실패 큐 건수와 실패 사유(설비·종류·시각), 체크포인트
/// - requeue-dead: 원인을 고친 뒤 실패 큐를 본 큐 맨 뒤로(실행 중인 수집기가 잡은 잠금을 얻지 못하면 거부 — 버퍼 순번 충돌 방지)
/// </summary>
public static class CollectorOps
{
    /// <summary>체크포인트 위치: 버퍼 폴더 아래 state/(버퍼 큐 파일과 섞이지 않게 — 34단계 결함 수정).</summary>
    public static string CheckpointPath(string bufferDir) => Path.Combine(bufferDir, "state", "checkpoint.json");

    /// <summary>버퍼 잠금 파일. 실행 중인 수집기가 들고 있고, 쓰기 운영 명령(--requeue-dead)은 얻지 못하면 거부한다.</summary>
    public static string LockPath(string bufferDir) => Path.Combine(bufferDir, "state", "collector.lock");

    /// <summary>
    /// 버퍼 폴더 독점 잠금. 다른 프로세스(또는 같은 프로세스의 다른 핸들)가 잡고 있으면 null.
    /// 프로세스가 죽으면 OS 가 핸들을 닫으므로 잠금이 남지 않는다(파일은 남아도 무해).
    /// </summary>
    public static IDisposable? TryLockBuffer(string bufferDir)
    {
        var path = LockPath(bufferDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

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
