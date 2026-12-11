using Mes.Application.Abstractions;
using Mes.Application.Inventory;
using Mes.Application.Quality;
using Mes.Application.Tracking;
using Mes.Application.WorkOrders;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Mes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Mes.Infrastructure.Seed;

/// <summary>
/// 데모 모드(34단계) 라이브 투입분. 가상 라인 시뮬레이터는 조립동에서 트레이 T0001, T0002 … 를 일정 간격으로 투입하는데,
/// 실제 공장에서 이 트레이들은 설비에 닿기 전에 MES 입고(셀-트레이 매핑)가 끝나 있어야 한다(아니면 시작 허가 거부 — 정상 동작).
/// 그 '앞 공정 입고'를 대신해, 시뮬레이터가 쓸 트레이 번호를 미리 입고해 둔다. 멱등: 이미 있는 트레이는 건너뛴다.
/// 시뮬레이션 데이터(가상 공장)이며 운영 경로에서는 쓰지 않는다(Mes:Demo:LiveTrays 설정이 있을 때만).
/// </summary>
public static class DemoLineFeed
{
    public const string ErpOrderNo = "PO-LIVE-0001";

    public sealed record Result(string WorkOrderNo, int Received, int Skipped);

    /// <summary>셀 ID: CL + 트레이 번호 4자리 + 슬롯 2자리 (바코드 규칙 ^C[A-Z][0-9]{6,}$).</summary>
    public static string CellId(int trayNumber, int slot) => $"CL{trayNumber:D4}{slot:D2}";

    /// <summary>시뮬레이터 트레이 번호 형식(Mes.Equipment.Protocols RegisterMap.TrayIdOf 와 같음 — 수집기 테스트에서 확인). 인프라는 설비 프로젝트를 참조하지 않는다.</summary>
    public static string TrayId(int number) => $"T{number:D4}";

    public static async Task<Result> EnsureAsync(Func<MesDbContext> newDb, IClock clock, IIdGenerator ids, int startNumber, int count, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(newDb);
        if (startNumber < 1 || count < 1 || startNumber + count > 10_000) throw new ArgumentOutOfRangeException(nameof(count), "트레이 번호는 T0001~T9999");
        var supervisor = new FixedCurrentUser(new UserContext("sv.choi", new HashSet<Role> { Role.Supervisor }));
        var operatorUser = new FixedCurrentUser(new UserContext("op.park", new HashSet<Role> { Role.Operator }));

        string no;
        await using (var db = newDb())
        {
            var wos = new WorkOrderService(db, clock, supervisor, ids);
            var wo = await wos.ReceiveFromErpAsync(new ErpWorkOrderDto(ErpOrderNo, FactorySeed.Item, count * 32,
                DateOnly.FromDateTime(clock.UtcNow.AddDays(7).UtcDateTime), "F1", "RELEASED"), ct);
            no = wo.No;
        }
        await using (var db = newDb())
        {
            var wo = await db.WorkOrders.AsNoTracking().SingleAsync(w => w.No == no, ct);
            if (wo.Status == Domain.WorkOrders.WorkOrderStatus.Planned)
                await new WorkOrderService(db, clock, supervisor, ids).ReleaseAsync(no, ct);
        }

        var wanted = Enumerable.Range(startNumber, count).Select(TrayId).ToList();
        HashSet<string> existing;
        await using (var db = newDb())
            existing = (await db.Trays.AsNoTracking().Where(t => wanted.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

        var received = 0;
        for (var n = startNumber; n < startNumber + count; n++)
        {
            var tray = TrayId(n);
            if (existing.Contains(tray)) continue;
            await using var db = newDb();
            var tracking = new TrackingService(db, clock, operatorUser, new InventoryService(db, ids), new SpcService(db, clock, operatorUser, ids));
            await tracking.ReceiveTrayAsync(new TrayReceiveRequest(tray, no, Enumerable.Range(1, 32).Select(s => CellId(n, s)).ToList()), ct);
            received++;
        }
        return new Result(no, received, count - received);
    }
}
