using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Audit;

public sealed record AuditDto(long Id, DateTimeOffset At, string Actor, string EntityType, string EntityKey, string Action,
    string ChangedFields, string? BeforeJson, string? AfterJson, string? Reason);

public sealed record AuditQuery(string? EntityType, string? EntityKey, string? Actor, DateTimeOffset? From, DateTimeOffset? To, int Page = 1, int PageSize = 50);

/// <summary>감사 로그 조회(17단계). 조회 자체도 권한(ViewAudit) 필요.</summary>
public sealed class AuditQueryService : AppServiceBase
{
    public AuditQueryService(IMesDbContext db, IClock clock, ICurrentUser user) : base(db, clock, user) { }

    public async Task<PagedResult<AuditDto>> SearchAsync(AuditQuery q, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(q);
        User.Ensure(Permission.ViewAudit);
        var x = Db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q.EntityType)) x = x.Where(a => a.EntityType == q.EntityType);
        if (!string.IsNullOrWhiteSpace(q.EntityKey)) x = x.Where(a => a.EntityKey.StartsWith(q.EntityKey));
        if (!string.IsNullOrWhiteSpace(q.Actor)) x = x.Where(a => a.Actor == q.Actor);
        if (q.From is not null) x = x.Where(a => a.At >= q.From);
        if (q.To is not null) x = x.Where(a => a.At < q.To);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var total = await x.CountAsync(ct);
        var items = await x.OrderByDescending(a => a.Id).Skip((Math.Max(1, q.Page) - 1) * size).Take(size).ToListAsync(ct);
        return new(items.Select(a => new AuditDto(a.Id, a.At, a.Actor, a.EntityType, a.EntityKey, a.Action.ToString(), a.ChangedFields, a.BeforeJson, a.AfterJson, a.Reason)).ToList(),
            total, q.Page, size);
    }
}
