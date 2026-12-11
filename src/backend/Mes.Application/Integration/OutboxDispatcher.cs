using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Mes.Domain.WorkOrders;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Integration;

public sealed record OutboxDispatchOptions
{
    public int BatchSize { get; init; } = 100;
    /// <summary>일시 장애 재시도 횟수 한도. MinRetryWindow 도 지나야 실패 큐(DeadLetter).</summary>
    public int MaxAttempts { get; init; } = 10;
    /// <summary>
    /// 일시 장애(ERP 다운)로는 재시도가 이 시간만큼 이어지기 전엔 실패 큐로 보내지 않는다(35단계).
    /// 기준은 생성 시각이 아니라 '누적 백오프' — 오래 쌓여 있다 처음 보내는 메시지가 첫 실패에 바로 실패 큐로 가지 않게(테스트가 잡음).
    /// 횟수만 보면 백오프 상한 10분 × 10회 ≈ 51분 장애에도 실패 큐 → 순서 그룹 전체가 막혀 사람이 재처리해야 했음.
    /// 업무 거절(REJECTED)은 이 창과 무관하게 바로 실패 큐.
    /// </summary>
    public TimeSpan MinRetryWindow { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMinutes(10);
}

public sealed record OutboxDispatchResult(int Sent, int Retrying, int DeadLettered, int Blocked, bool ErpUnavailable);

/// <summary>
/// 아웃박스 → ERP 전송(27단계). 호스트 서비스가 주기 호출(28단계).
///  - 대상: Pending/Failed 이고 NextAttemptAt ≤ now, Seq(생성 순) 순서
///  - 순서 그룹(OrderingKey, 재고는 품목별): 그룹의 '가장 오래된 미완료 메시지'만 보낼 수 있다(head-of-line).
///    앞 메시지가 재시도 대기거나 실패 큐에 있으면 뒤 메시지는 막힌다 — ERP 재고는 차분이라 순서가 바뀌면 음수 재고로 거절된다
///  - 일시 장애(ErpUnavailableException): 지수 백오프 + 결정적 지터, 횟수 한도와 시간 창(기본 24h)을 모두 넘으면 실패 큐. ERP 가 죽었으면 이번 회차는 거기서 중단
///  - 업무 거절(REJECTED): 재시도해도 같으므로 바로 실패 큐 → 사람이 원인 해결 후 재처리(OutboxAdminService)
///  - ACCEPTED/DUPLICATE/STALE: 완료. 메시지마다 저장 → '보냈는데 저장 전 크래시' 는 다음 회차에 DUPLICATE 로 끝난다(ERP 멱등)
///  - 실적 보고가 반영되면 작업지시 자동 마감(완료 상태이고 수량이 그대로일 때만)
/// 전제: 디스패처는 한 인스턴스(ADR-005). 여러 인스턴스면 MSSQL UPDLOCK/READPAST 로 행 점유가 필요 — 후속 과제.
/// </summary>
public sealed class OutboxDispatcher
{
    public const string SystemActor = "system.outbox";
    private static readonly OutboxStatus[] Unfinished = [OutboxStatus.Pending, OutboxStatus.Failed, OutboxStatus.DeadLetter];
    private readonly IErpClient _erp;
    private readonly Func<IMesDbContext> _newDb;
    private readonly IClock _clock;
    private readonly OutboxDispatchOptions _opt;

    public OutboxDispatcher(IErpClient erp, Func<IMesDbContext> newDb, IClock clock, OutboxDispatchOptions? options = null)
    {
        _erp = erp;
        _newDb = newDb;
        _clock = clock;
        _opt = options ?? new OutboxDispatchOptions();
        _deadLetterAttempts = DeadLetterAttempts(_opt);
    }

    private readonly int _deadLetterAttempts;

    /// <summary>일시 장애 실패 큐 기준 횟수 = max(MaxAttempts, 누적 백오프(지터 제외)가 MinRetryWindow 를 덮는 횟수). 기본값이면 ≈ 150회(약 24h).</summary>
    public static int DeadLetterAttempts(OutboxDispatchOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        var n = 0;
        var total = 0.0;
        while (total < o.MinRetryWindow.TotalSeconds)
        {
            n++;
            total += Math.Min(o.BaseDelay.TotalSeconds * Math.Pow(2, n - 1), o.MaxDelay.TotalSeconds);
        }
        return Math.Max(o.MaxAttempts, n);
    }

    public async Task<OutboxDispatchResult> DispatchAsync(CancellationToken ct = default)
    {
        await using var db = _newDb();
        var now = _clock.UtcNow;
        var due = await db.OutboxMessages
            .Where(m => (m.Status == OutboxStatus.Pending || m.Status == OutboxStatus.Failed) && m.NextAttemptAt <= now)
            .OrderBy(m => m.Seq).Take(_opt.BatchSize).ToListAsync(ct);
        if (due.Count == 0) return new(0, 0, 0, 0, false);

        // 순서 그룹별 미완료 메시지 Seq 큐(오래된 순)
        var keys = due.Where(m => m.OrderingKey != null).Select(m => m.OrderingKey!).Distinct().ToList();
        var heads = (await db.OutboxMessages
                .Where(m => m.OrderingKey != null && keys.Contains(m.OrderingKey) && Unfinished.Contains(m.Status))
                .Select(m => new { m.OrderingKey, m.Seq }).ToListAsync(ct))
            .GroupBy(x => x.OrderingKey!)
            .ToDictionary(g => g.Key, g => new Queue<long>(g.Select(x => x.Seq).Order()), StringComparer.Ordinal);
        var halted = new HashSet<string>(StringComparer.Ordinal);

        int sent = 0, retrying = 0, dead = 0, blocked = 0;
        foreach (var m in due)
        {
            if (m.OrderingKey is { } key && (halted.Contains(key) || heads[key].Peek() != m.Seq))
            {
                blocked++;
                continue;
            }
            ErpAck ack;
            try
            {
                ack = await SendAsync(m, ct);
            }
            catch (ErpUnavailableException e)
            {
                m.Attempts++;
                m.LastError = e.Message;
                if (m.Attempts >= _deadLetterAttempts)
                {
                    m.Status = OutboxStatus.DeadLetter;
                    dead++;
                }
                else
                {
                    m.Status = OutboxStatus.Failed;
                    m.NextAttemptAt = now + Backoff(m.Seq, m.Attempts);
                    retrying++;
                }
                await db.SaveChangesAsync(ct);
                return new(sent, retrying, dead, blocked, true); // ERP 장애: 남은 메시지도 실패할 것 → 이번 회차 중단
            }

            m.Attempts++;
            m.AckStatus = ack.Status;
            m.AckErrorCode = ack.ErrorCode;
            if (ack.Status == "REJECTED")
            {
                m.Status = OutboxStatus.DeadLetter;
                m.LastError = $"{ack.ErrorCode}: {ack.ErrorMessage}";
                dead++;
                if (m.OrderingKey is { } k) halted.Add(k);
            }
            else
            {
                m.Status = OutboxStatus.Sent;
                m.SentAt = now;
                m.LastError = null;
                sent++;
                if (m.OrderingKey is { } k) heads[k].Dequeue();
                if (m.Type == OutboxTypes.ProductionReport && ack.Status != "STALE")
                    await CloseWorkOrderIfReportedAsync(db, OutboxWriter.Read<ErpProductionReportDto>(m), now, ct);
            }
            await db.SaveChangesAsync(ct);
        }
        return new(sent, retrying, dead, blocked, false);
    }

    /// <summary>지수 백오프(Base·2^(n−1), 최대 MaxDelay) × 결정적 지터 ±20%(Seq 기반 — 동시에 실패한 메시지가 같은 순간 몰리지 않게).</summary>
    public TimeSpan Backoff(long seq, int attempts)
    {
        var exp = Math.Min(_opt.BaseDelay.TotalSeconds * Math.Pow(2, Math.Max(0, attempts - 1)), _opt.MaxDelay.TotalSeconds);
        var jitter = ((seq * 7919 + attempts * 31) % 41 - 20) / 100.0;
        return TimeSpan.FromSeconds(Math.Round(exp * (1 + jitter), 3));
    }

    private Task<ErpAck> SendAsync(OutboxMessage m, CancellationToken ct) => m.Type switch
    {
        OutboxTypes.ProductionReport => _erp.SendProductionReportAsync(OutboxWriter.Read<ErpProductionReportDto>(m), ct),
        OutboxTypes.InventoryMovement => _erp.SendInventoryMovementAsync(OutboxWriter.Read<ErpInventoryMovementDto>(m), ct),
        _ => Task.FromResult(new ErpAck(m.MessageKey, "REJECTED", "UNKNOWN_TYPE", $"알 수 없는 아웃박스 유형 {m.Type}")),
    };

    private static async Task CloseWorkOrderIfReportedAsync(IMesDbContext db, ErpProductionReportDto r, DateTimeOffset now, CancellationToken ct)
    {
        var wo = await db.WorkOrders.SingleOrDefaultAsync(w => w.No == r.WorkOrderNo, ct);
        // 보고 후 재개·실적 수정이 있었다면 이 보고는 최신이 아니다 → 마감하지 않는다(새 완료 때 새 보고가 나간다)
        if (wo is null || wo.Status != WorkOrderStatus.Completed || wo.GoodQty != r.GoodQty || wo.DefectQty != r.DefectQty) return;
        wo.Close(now);
        db.AuditEntries.Add(new AuditEntry(now, SystemActor, "WorkOrder", wo.No, AuditAction.StatusChange,
            AuditDiff.Serialize(new { Status = nameof(WorkOrderStatus.Completed) }), AuditDiff.Serialize(new { Status = nameof(WorkOrderStatus.Closed) }),
            $"ERP 실적 반영 확인({r.MessageId}) → 자동 마감"));
    }
}
