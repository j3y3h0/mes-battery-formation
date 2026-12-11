using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Application.WorkOrders;
using Mes.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Integration;

public sealed record ErpSyncResult(int Received, int Created, int Cancelled, long Cursor, IReadOnlyList<string> Failures);

/// <summary>
/// IF-01: ERP 생산오더를 커서로 가져와 MES 작업지시로 반영(신규·취소). 주기 실행(호스트 서비스, 28단계).
///  - 커서는 DB(IntegrationState)에 저장 → 재시작해도 이어서
///  - 같은 오더를 다시 받아도 ReceiveFromErpAsync 가 멱등
///  - 업무 오류(MES 에 없는 품목 등)는 감사 로그에 남기고 커서는 진행(한 건 때문에 전체가 멈추지 않게). 재처리는 ERP 에서 오더를 다시 수정하면 버전이 바뀌어 다시 내려온다
/// </summary>
public sealed class ErpWorkOrderSync
{
    public const string CursorKey = "erp.work-orders.cursor";
    private readonly IErpClient _erp;
    private readonly Func<IMesDbContext> _newDb;
    private readonly Func<IMesDbContext, WorkOrderService> _service;
    private readonly IClock _clock;

    public ErpWorkOrderSync(IErpClient erp, Func<IMesDbContext> newDb, Func<IMesDbContext, WorkOrderService> service, IClock clock)
    {
        _erp = erp;
        _newDb = newDb;
        _service = service;
        _clock = clock;
    }

    public async Task<ErpSyncResult> SyncAsync(CancellationToken ct = default)
    {
        long cursor;
        await using (var db = _newDb())
            cursor = long.TryParse((await db.IntegrationStates.AsNoTracking().SingleOrDefaultAsync(s => s.Key == CursorKey, ct))?.Value, out var c) ? c : 0;
        var page = await _erp.GetWorkOrdersAsync(cursor, ct);
        int created = 0, cancelled = 0;
        var failures = new List<string>();
        foreach (var dto in page.Orders)
        {
            await using var db = _newDb();
            try
            {
                var existed = await db.WorkOrders.AnyAsync(w => w.ErpOrderNo == dto.ErpOrderNo, ct);
                var wo = await _service(db).ReceiveFromErpAsync(dto, ct);
                if (!existed) created++;
                if (dto.Status == "CANCELLED" && wo.Status == "Cancelled") cancelled++;
            }
            catch (Exception e) when (e is DomainException or NotFoundException)
            {
                failures.Add($"{dto.ErpOrderNo}: {e.Message}");
            }
        }
        await using (var mdb = _newDb())
        {
            var state = await mdb.IntegrationStates.SingleOrDefaultAsync(s => s.Key == CursorKey, ct);
            if (state is null) mdb.IntegrationStates.Add(state = new IntegrationState { Key = CursorKey });
            state.Value = page.NextCursor.ToString(System.Globalization.CultureInfo.InvariantCulture);
            state.UpdatedAt = _clock.UtcNow;
            foreach (var f in failures)
                mdb.AuditEntries.Add(new Mes.Domain.Security.AuditEntry(_clock.UtcNow, "system.erp-sync", "ErpWorkOrder", f.Split(':')[0],
                    Mes.Domain.Security.AuditAction.Create, null, null, "ERP 오더 수신 실패: " + f));
            await mdb.SaveChangesAsync(ct);
        }
        return new ErpSyncResult(page.Orders.Count, created, cancelled, page.NextCursor, failures);
    }
}
