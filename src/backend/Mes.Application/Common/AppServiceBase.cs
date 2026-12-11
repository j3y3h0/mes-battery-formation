using Mes.Application.Abstractions;
using Mes.Domain.Common;
using Mes.Domain.Security;

namespace Mes.Application.Common;

/// <summary>유스케이스 공통 의존성과 감사 로그 기록.</summary>
public abstract class AppServiceBase
{
    protected AppServiceBase(IMesDbContext db, IClock clock, ICurrentUser user)
    {
        Db = db;
        Clock = clock;
        CurrentUser = user;
    }

    protected IMesDbContext Db { get; }
    protected IClock Clock { get; }
    protected ICurrentUser CurrentUser { get; }
    protected UserContext User => CurrentUser.User;
    protected DateTimeOffset Now => Clock.UtcNow;

    protected void Audit(string entityType, string key, AuditAction action, object? before, object? after, string? reason = null) =>
        Db.AuditEntries.Add(new AuditEntry(Now, User.UserId, entityType, key, action,
            before is null ? null : AuditDiff.Serialize(before),
            after is null ? null : AuditDiff.Serialize(after),
            reason));
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
