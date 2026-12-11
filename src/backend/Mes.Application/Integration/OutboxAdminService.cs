using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Application.Persistence;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Integration;

public sealed record OutboxMessageView(Guid Id, long Seq, string Type, string MessageKey, string? OrderingKey, string Status, int Attempts,
    DateTimeOffset CreatedAt, DateTimeOffset? NextAttemptAt, DateTimeOffset? SentAt, string? AckStatus, string? AckErrorCode, string? LastError,
    Guid? BlockedBy);

/// <summary>아웃박스 상태별 건수(32단계 지표: 실패 큐 길이, 가장 오래된 미전송 나이).</summary>
public sealed record OutboxStats(int Pending, int Failed, int DeadLetter, int Sent, int Resolved, TimeSpan? OldestUnsentAge);

/// <summary>
/// 실패 큐 운영(27단계). 사람이 원인을 해결한 뒤:
///  - Requeue: 같은 MessageId 로 다시 보낸다(ERP 는 거절을 기억하지 않으므로 다시 평가됨). Attempts 0 으로
///  - Resolve: 보내지 않고 닫는다(예: ERP 에서 직접 조정함). 같은 순서 그룹의 뒤 메시지가 풀린다
/// 둘 다 사유 필수 + 감사 로그. 권한: ManageIntegration.
/// </summary>
public sealed class OutboxAdminService : AppServiceBase
{
    public OutboxAdminService(IMesDbContext db, IClock clock, ICurrentUser user) : base(db, clock, user) { }

    public async Task<IReadOnlyList<OutboxMessageView>> ListAsync(OutboxStatus? status = null, int take = 200, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageIntegration);
        var q = Db.OutboxMessages.AsNoTracking();
        if (status is { } s) q = q.Where(m => m.Status == s);
        var rows = await q.OrderByDescending(m => m.Seq).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);

        // 막힌 메시지 표시: 같은 그룹의 더 오래된 실패 큐 메시지
        var keys = rows.Where(r => r.OrderingKey != null && r.Status is OutboxStatus.Pending or OutboxStatus.Failed).Select(r => r.OrderingKey!).Distinct().ToList();
        var deadHeads = await Db.OutboxMessages.AsNoTracking()
            .Where(m => m.Status == OutboxStatus.DeadLetter && m.OrderingKey != null && keys.Contains(m.OrderingKey))
            .Select(m => new { m.OrderingKey, m.Seq, m.Id }).ToListAsync(ct);
        return rows.Select(m => new OutboxMessageView(m.Id, m.Seq, m.Type, m.MessageKey, m.OrderingKey, m.Status.ToString(), m.Attempts,
            m.CreatedAt, m.NextAttemptAt, m.SentAt, m.AckStatus, m.AckErrorCode, m.LastError,
            m.Status is OutboxStatus.Pending or OutboxStatus.Failed
                ? deadHeads.Where(d => d.OrderingKey == m.OrderingKey && d.Seq < m.Seq).OrderBy(d => d.Seq).Select(d => (Guid?)d.Id).FirstOrDefault()
                : null)).ToList();
    }

    public Task<OutboxMessageView> RequeueAsync(Guid id, string reason, CancellationToken ct = default) =>
        Change(id, reason, "Requeue", m =>
        {
            m.Status = OutboxStatus.Pending;
            m.Attempts = 0;
            m.NextAttemptAt = Now;
        }, ct);

    public Task<OutboxMessageView> ResolveAsync(Guid id, string reason, CancellationToken ct = default) =>
        Change(id, reason, "Resolve", m => m.Status = OutboxStatus.Resolved, ct);

    public async Task<OutboxStats> StatsAsync(CancellationToken ct = default)
    {
        var counts = await Db.OutboxMessages.GroupBy(m => m.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        int N(OutboxStatus s) => counts.SingleOrDefault(c => c.Key == s)?.N ?? 0;
        var oldest = await Db.OutboxMessages.Where(m => m.Status == OutboxStatus.Pending || m.Status == OutboxStatus.Failed || m.Status == OutboxStatus.DeadLetter)
            .OrderBy(m => m.Seq).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct);
        return new(N(OutboxStatus.Pending), N(OutboxStatus.Failed), N(OutboxStatus.DeadLetter), N(OutboxStatus.Sent), N(OutboxStatus.Resolved),
            oldest is { } o ? Now - o : null);
    }

    private async Task<OutboxMessageView> Change(Guid id, string reason, string action, Action<OutboxMessage> apply, CancellationToken ct)
    {
        User.Ensure(Permission.ManageIntegration);
        Guard.NotBlank(reason, "사유");
        var m = await Db.OutboxMessages.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("아웃박스 메시지", id.ToString());
        if (m.Status != OutboxStatus.DeadLetter)
            throw new DomainException("outbox_not_dead", $"실패 큐(DeadLetter) 메시지만 {action} 할 수 있습니다. 현재 {m.Status}.");
        var before = new { Status = m.Status.ToString(), m.Attempts, m.AckErrorCode };
        apply(m);
        Audit("OutboxMessage", m.MessageKey, AuditAction.Update, before, new { Status = m.Status.ToString(), m.Attempts }, $"{action}: {reason}");
        await Db.SaveChangesAsync(ct);
        return new(m.Id, m.Seq, m.Type, m.MessageKey, m.OrderingKey, m.Status.ToString(), m.Attempts, m.CreatedAt, m.NextAttemptAt, m.SentAt,
            m.AckStatus, m.AckErrorCode, m.LastError, null);
    }
}
