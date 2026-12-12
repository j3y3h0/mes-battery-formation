using Mes.Contracts;

namespace Mes.Collector.Reliability;

/// <summary>하트비트 내용 만들기(report §5-4). 버퍼 대기·실패 큐·가장 오래된 미전송 나이 + 통신 두절 설비 수.</summary>
public static class CollectorHeartbeat
{
    public static CollectorHeartbeatDto Build(string collectorId, DiskBufferSink buffer, int equipmentTotal, int equipmentOffline, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        var oldest = buffer.OldestPendingAt();
        return new CollectorHeartbeatDto(collectorId, now, buffer.Pending, buffer.DeadLetters,
            oldest is { } o ? Math.Round(Math.Max(0, (now - o).TotalSeconds), 1) : null, equipmentTotal, equipmentOffline,
            typeof(CollectorHeartbeat).Assembly.GetName().Version?.ToString());
    }
}
