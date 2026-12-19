using Mes.Application.Inventory;
using Mes.Domain.Tracking;
using Mes.Application.Integration;
using Mes.Application.Persistence;
using Mes.Application.Tests;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Mes.Domain.Security;
using Mes.Erp.Mock;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Mes.Erp.Tests;

/// <summary>
/// 27단계: 아웃박스 디스패처(재시도·백오프·순서·실패 큐) + 재처리 + 일일 재고 대사.
/// MES(SQLite) ↔ 가상 ERP(TestServer, 실제 HTTP 클라이언트), 시계는 하나를 공유.
/// </summary>
public class OutboxTests : IDisposable
{
    private readonly MesFixture _f = new();
    private readonly ErpHarness _h;
    private readonly OutboxDispatcher _d;

    public OutboxTests()
    {
        _h = new ErpHarness(_f.Clock);
        _d = new OutboxDispatcher(_h.Client, _f.NewDb, _f.Clock);
    }

    public void Dispose()
    {
        _h.Dispose();
        _f.Dispose();
    }

    private static IReadOnlyList<CellValues> Values(int n, Func<int, Dictionary<string, double>> make) =>
        Enumerable.Range(1, n).Select(i => new CellValues(i, make(i))).ToList();

    /// <summary>ERP·MES 양쪽에 오더 → 트레이 1개를 그레이딩까지. 재고 이동 5건(입고·투입·A·B·폐기)이 아웃박스에 쌓인다.</summary>
    private async Task<string> RunTrayAsync()
    {
        _h.Erp.CreateOrder("PO-1001", FactorySeed.Item, 3200, new DateOnly(2026, 12, 1));
        var wo = await _f.ReleasedErpOrderAsync("PO-1001");
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, MesFixture.CellIds("CF1261201")));
        Assert.True((await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-01", "T0001", FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()))).Allowed);
        _f.Clock.Advance(TimeSpan.FromHours(6));
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.CycleCompleted, tray: "T0001", cycle: 1,
            cells: Values(32, i => new() { ["CapacityAh"] = i == 1 ? 52.0 : i == 2 ? 54.5 : 55.6, ["Ocv0V"] = 3.700 })));
        await _f.Events().HandleAsync(_f.Evt("AGR-01", EquipmentEventType.TrayLoaded, tray: "T0001"));
        _f.Clock.Advance(TimeSpan.FromHours(72));
        await _f.Events().HandleAsync(_f.Evt("AGR-01", EquipmentEventType.CycleCompleted, tray: "T0001"));
        await _f.Events().HandleAsync(_f.Evt("OCV-01", EquipmentEventType.TrayLoaded, tray: "T0001"));
        _f.Clock.Advance(TimeSpan.FromMinutes(3));
        await _f.Events().HandleAsync(_f.Evt("OCV-01", EquipmentEventType.CycleCompleted, tray: "T0001",
            cells: Values(32, _ => new() { ["Ocv1V"] = 3.698, ["IrMilliOhm"] = 0.9 })));
        await _f.Events().HandleAsync(_f.Evt("GRD-01", EquipmentEventType.TrayLoaded, tray: "T0001"));
        _f.Clock.Advance(TimeSpan.FromMinutes(4));
        await _f.Events().HandleAsync(_f.Evt("GRD-01", EquipmentEventType.CycleCompleted, tray: "T0001"));
        return wo;
    }

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var db = _f.NewDb();
        return await db.OutboxMessages.AsNoTracking().OrderBy(m => m.Seq).ToListAsync();
    }

    private StockReconciliationService Reconciler() => new(_f.NewDb(), _h.Client, _f.Clock);

    private OutboxAdminService Admin() => _f.As(Users.Admin, db => new OutboxAdminService(db, _f.Clock, _f.User));

    private IReadOnlyList<string> ErpAcceptedMovements() =>
        _h.Erp.Messages().Where(m => m.Interface == "IF-03" && m.Status == "ACCEPTED").Select(m => m.MessageId).Reverse().ToList(); // Messages() 는 최신순

    [Fact]
    public async Task 정상흐름_재고이동이_순서대로_반영되고_대사가_일치하며_실적보고후_작업지시가_마감된다()
    {
        var wo = await RunTrayAsync();
        var outbox = await OutboxAsync();
        Assert.Equal(5, outbox.Count);
        Assert.All(outbox, m => Assert.Equal("INV:" + FactorySeed.Item, m.OrderingKey));

        Assert.Equal(new OutboxDispatchResult(5, 0, 0, 0, false), await _d.DispatchAsync());
        Assert.Equal(outbox.Select(m => m.MessageKey), ErpAcceptedMovements()); // 생성 순서 = ERP 반영 순서
        Assert.Equal(new OutboxDispatchResult(0, 0, 0, 0, false), await _d.DispatchAsync()); // 보낼 것 없음

        var rec = await Reconciler().RunAsync();
        Assert.Equal((3, 0, 0), (rec.Ok, rec.InFlight, rec.Mismatch)); // FG-A 30, FG-B 1, SCRAP 1 (입고·WIP 는 0)
        Assert.Contains(rec.Lines, l => (l.Location, l.MesQty, l.ErpQty) == ("FG-A", 30, 30));

        await _f.WorkOrders().CompleteAsync(wo);
        Assert.Equal(1, (await _d.DispatchAsync()).Sent);
        Assert.Equal((31, 1), (_h.Erp.GetProduction("PO-1001")!.GoodQty, _h.Erp.GetProduction("PO-1001")!.DefectQty));
        Assert.Equal("Closed", (await _f.WorkOrders().GetAsync(wo)).Status);
        await using var db = _f.NewDb();
        Assert.True(await db.AuditEntries.AnyAsync(a => a.Actor == OutboxDispatcher.SystemActor && a.EntityKey == wo));
    }

    [Fact]
    public async Task ERP장애면_지수백오프로_재시도하고_복구후_순서를_지켜_보낸다()
    {
        await RunTrayAsync();
        var t0 = _f.Clock.UtcNow;
        _h.Erp.SetFaults(new ErpFaults { Down = true });

        Assert.Equal(new OutboxDispatchResult(0, 1, 0, 0, true), await _d.DispatchAsync()); // 첫 메시지 실패 → 회차 중단
        var head = (await OutboxAsync())[0];
        Assert.Equal((OutboxStatus.Failed, 1), (head.Status, head.Attempts));
        Assert.Equal(t0 + _d.Backoff(head.Seq, 1), head.NextAttemptAt);
        await Assert.ThrowsAsync<ErpUnavailableException>(() => Reconciler().RunAsync()); // 대사도 ERP 없이는 하지 않는다

        // 백오프 전: 머리는 아직 대기, 뒤 4건은 같은 품목 순서 그룹이라 막힌다(먼저 보내면 ERP 재고가 음수)
        Assert.Equal(new OutboxDispatchResult(0, 0, 0, 4, false), await _d.DispatchAsync());

        _f.Clock.Advance(_d.Backoff(head.Seq, 1));
        Assert.True((await _d.DispatchAsync()).ErpUnavailable);
        Assert.Equal(2, (await OutboxAsync())[0].Attempts);

        _h.Erp.SetFaults(new ErpFaults());
        _f.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(5, (await _d.DispatchAsync()).Sent);
        Assert.Equal((await OutboxAsync()).Select(m => m.MessageKey), ErpAcceptedMovements());
        Assert.Equal(0, (await Reconciler().RunAsync()).Mismatch);
    }

    [Fact]
    public async Task 순서그룹이_막혀도_다른_그룹은_나간다()
    {
        var wo = await RunTrayAsync();
        await _f.WorkOrders().CompleteAsync(wo); // 실적 보고(순서 그룹 없음 — 누적 스냅샷 + STALE 로 순서 무관)
        _h.Erp.SetFaults(new ErpFaults { FailNext = 1 });
        Assert.True((await _d.DispatchAsync()).ErpUnavailable); // 입고 메시지 1회 실패

        var r = await _d.DispatchAsync();
        Assert.Equal((1, 4), (r.Sent, r.Blocked)); // 재고 4건은 막히고 실적은 나감
        Assert.Equal("Closed", (await _f.WorkOrders().GetAsync(wo)).Status);
    }

    [Fact]
    public async Task 업무거절은_실패큐로_가고_같은품목_뒤메시지를_막으며_재처리하면_풀린다()
    {
        await RunTrayAsync();
        _h.Erp.SetFaults(new ErpFaults { RejectNextMovements = 1 }); // ERP 마스터 누락
        Assert.Equal(new OutboxDispatchResult(0, 0, 1, 4, false), await _d.DispatchAsync());
        var dead = (await OutboxAsync())[0];
        Assert.Equal((OutboxStatus.DeadLetter, "REJECTED", "MASTER_MISSING"), (dead.Status, dead.AckStatus, dead.AckErrorCode));

        // 대사: 차이는 전부 '전송 중' 으로 설명된다 → MISMATCH 아님
        var rec = await Reconciler().RunAsync();
        Assert.Equal((0, 3, 0), (rec.Ok, rec.InFlight, rec.Mismatch));
        Assert.Contains("IN_FLIGHT", rec.ToMarkdown(), StringComparison.Ordinal);

        // 운영 화면: 막힌 메시지는 무엇 때문에 막혔는지 보인다
        var list = await Admin().ListAsync();
        Assert.Equal(4, list.Count(v => v.BlockedBy == dead.Id));
        Assert.Equal(1, (await Admin().StatsAsync()).DeadLetter);

        // 권한·상태 검사
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.As(Users.Supervisor, db => new OutboxAdminService(db, _f.Clock, _f.User)).RequeueAsync(dead.Id, "x"));
        var second = (await OutboxAsync())[1].Id;
        await Assert.ThrowsAsync<DomainException>(() => Admin().RequeueAsync(second, "x"));

        await Admin().RequeueAsync(dead.Id, "ERP 저장위치 마스터 등록 완료(가상)");
        Assert.Equal(5, (await _d.DispatchAsync()).Sent); // ERP 는 거절을 기억하지 않으므로 같은 MessageId 가 다시 평가됨
        Assert.Equal(3, (await Reconciler().RunAsync()).Ok);
        await using var db = _f.NewDb();
        Assert.True(await db.AuditEntries.AnyAsync(a => a.EntityType == "OutboxMessage" && a.Actor == "admin.it" && a.Reason!.StartsWith("Requeue")));
    }

    [Fact]
    public async Task ERP에서_직접_조정하고_실패큐를_해결처리하면_뒤메시지가_나간다()
    {
        await RunTrayAsync();
        _h.Erp.SetFaults(new ErpFaults { RejectNextMovements = 1 });
        await _d.DispatchAsync();
        var dead = (await OutboxAsync())[0];

        _h.Erp.ManualAdjust(FactorySeed.Item, "F1-IN", 32); // ERP 담당자가 입고를 직접 처리
        await Admin().ResolveAsync(dead.Id, "ERP 에서 수기 입고 처리(전표 가상)");
        Assert.Equal(4, (await _d.DispatchAsync()).Sent);
        var rec = await Reconciler().RunAsync();
        Assert.Equal((3, 0), (rec.Ok, rec.Mismatch)); // 해결된 메시지는 전송 중으로 세지 않는다
        Assert.Equal(1, (await Admin().StatsAsync()).Resolved);
    }

    /// <summary>
    /// 35단계(전/후 시뮬레이션 모델링 중 발견): 횟수 한도(10회)만 있으면 백오프 상한(10분) 때문에 ERP 가 약 51분만 멈춰도
    /// 메시지가 실패 큐로 가고, 순서 그룹 전체가 막혀 사람이 재처리해야 했다. 일시 장애는 '시간 창(기본 24h)'이 지나야 실패 큐.
    /// </summary>
    [Fact]
    public async Task ERP가_세시간_멈춰도_하루_창_안이면_실패큐로_가지_않고_복구후_모두_나간다()
    {
        await RunTrayAsync();
        _h.Erp.SetFaults(new ErpFaults { Down = true });
        for (var i = 0; i < 180; i++) // 3시간, 1분마다 회차
        {
            await _d.DispatchAsync();
            _f.Clock.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.DoesNotContain(await OutboxAsync(), m => m.Status == OutboxStatus.DeadLetter);
        Assert.True((await OutboxAsync())[0].Attempts >= 10); // 횟수로는 예전 한도를 넘었다
        Assert.InRange(OutboxDispatcher.DeadLetterAttempts(new OutboxDispatchOptions()), 140, 160); // 기본: 누적 백오프 ≈ 24h
        Assert.Equal(3, OutboxDispatcher.DeadLetterAttempts(new OutboxDispatchOptions { MaxAttempts = 3, MinRetryWindow = TimeSpan.Zero }));

        _h.Erp.SetFaults(new ErpFaults());
        for (var i = 0; i < 3; i++)
        {
            _f.Clock.Advance(TimeSpan.FromMinutes(10)); // 백오프 상한
            await _d.DispatchAsync();
        }
        Assert.All(await OutboxAsync(), m => Assert.Equal(OutboxStatus.Sent, m.Status));
        Assert.Equal(0, (await Reconciler().RunAsync()).Mismatch);
    }

    [Fact]
    public async Task 재시도_한도를_넘으면_실패큐로_간다()
    {
        await RunTrayAsync();
        var d = new OutboxDispatcher(_h.Client, _f.NewDb, _f.Clock, new OutboxDispatchOptions { MaxAttempts = 3, MinRetryWindow = TimeSpan.Zero });
        _h.Erp.SetFaults(new ErpFaults { Down = true });
        for (var i = 0; i < 3; i++)
        {
            await d.DispatchAsync();
            _f.Clock.Advance(TimeSpan.FromMinutes(15));
        }
        var head = (await OutboxAsync())[0];
        Assert.Equal((OutboxStatus.DeadLetter, 3), (head.Status, head.Attempts));
        Assert.NotNull(head.LastError);
        Assert.Equal(new OutboxDispatchResult(0, 0, 0, 4, false), await d.DispatchAsync()); // 이후엔 막힘만
    }

    [Fact]
    public void 백오프는_지수로_늘고_상한과_지터_20퍼센트_안에_있다()
    {
        var o = new OutboxDispatchOptions();
        for (long seq = 1; seq < 50; seq++)
            for (var n = 1; n <= 12; n++)
            {
                var nominal = Math.Min(10 * Math.Pow(2, n - 1), 600);
                var s = _d.Backoff(seq, n).TotalSeconds;
                Assert.InRange(s, nominal * 0.8, nominal * 1.2);
                Assert.Equal(s, _d.Backoff(seq, n).TotalSeconds); // 결정적
            }
        Assert.True(_d.Backoff(1, 1) != _d.Backoff(2, 1) || _d.Backoff(1, 1) != _d.Backoff(3, 1)); // 동시 실패가 한 순간에 몰리지 않게
        Assert.Equal(TimeSpan.FromMinutes(10), o.MaxDelay);
    }

    [Fact]
    public async Task 보고후_작업지시를_재개했으면_마감하지_않고_재완료때_새보고로_마감한다()
    {
        var wo = await RunTrayAsync();
        await _d.DispatchAsync();
        await _f.WorkOrders().CompleteAsync(wo);
        await _f.WorkOrders().ReopenAsync(wo); // 보고가 나가기 전에 재개
        Assert.Equal(1, (await _d.DispatchAsync()).Sent);
        Assert.Equal("InProgress", (await _f.WorkOrders().GetAsync(wo)).Status);

        _f.Clock.Advance(TimeSpan.FromMinutes(5));
        await _f.WorkOrders().CompleteAsync(wo); // 수량 그대로 재완료 → 키가 겹치지 않아야 한다
        Assert.Equal(1, (await _d.DispatchAsync()).Sent);
        Assert.Equal("Closed", (await _f.WorkOrders().GetAsync(wo)).Status);
    }

    [Fact]
    public async Task 전송후_저장전에_죽어도_재전송은_DUPLICATE로_끝나_ERP재고가_두번_반영되지_않는다()
    {
        await RunTrayAsync();
        var first = (await OutboxAsync())[0];
        // 디스패처가 보낸 직후 프로세스가 죽은 상황: ERP 는 받았지만 MES 아웃박스는 Pending 그대로
        Assert.Equal("ACCEPTED", (await _h.Client.SendInventoryMovementAsync(OutboxWriter.Read<ErpInventoryMovementDto>(first))).Status);

        Assert.Equal(5, (await _d.DispatchAsync()).Sent);
        Assert.Equal("DUPLICATE", (await OutboxAsync())[0].AckStatus);
        Assert.Equal(0, (await Reconciler().RunAsync()).Mismatch);
    }

    [Fact]
    public async Task MES_모르게_ERP재고를_바꾸면_대사에서_MISMATCH로_잡힌다()
    {
        await RunTrayAsync();
        await _d.DispatchAsync();
        _h.Erp.ManualAdjust(FactorySeed.Item, "FG-A", -2);

        var rec = await Reconciler().RunAsync();
        var line = Assert.Single(rec.Lines, l => l.Status == StockReconciliationService.MismatchStatus);
        Assert.Equal(("FG-A", 30, 28, 2), (line.Location, line.MesQty, line.ErpQty, line.UnexplainedQty));
        Assert.StartsWith("# 재고 대사", rec.ToMarkdown(), StringComparison.Ordinal);
        await using var db = _f.NewDb();
        Assert.Equal(rec.Lines.Count, await db.StockReconciliationLines.CountAsync());
    }
    [Fact]
    public async Task ShipmentScanChecksGradeAndCommitsCellWithStockAndOutbox()
    {
        await RunTrayAsync();
        Assert.Equal(5, (await _d.DispatchAsync()).Sent);
        var order = new ErpShipmentOrderDto("SHP001", FactorySeed.Item, "A", 2, "CUST",
            new DateOnly(2027, 1, 2), "RELEASED", 0);
        await using var db = _f.NewDb();
        var ids = await db.Cells.Where(c => c.Grade == Grade.A).Select(c => c.Id).Take(2).ToListAsync();
        _f.User.User = Users.Admin;
        var service = new ShipmentService(db, new InventoryService(db, _f.Ids), _f.User, _f.Clock);
        await Assert.ThrowsAsync<DomainException>(() => service.ScanAsync(order with { Grade = "B" }, ids[0]));
        await Assert.ThrowsAsync<DomainException>(() => service.ScanAsync(order with { Status = "CANCELLED" }, ids[0]));
        Assert.True(await service.ScanAsync(order, ids[0]));
        Assert.False(await service.ScanAsync(order, ids[0]));
        await Assert.ThrowsAsync<DomainException>(() => service.ScanAsync(order, ids[1]));
        var movement = OutboxWriter.Read<ErpInventoryMovementDto>((await OutboxAsync()).Last());
        Assert.Equal(("Ship", "SHP001", "FG-A", 1), (movement.MovementType, movement.ErpOrderNo, movement.FromLocation, movement.Quantity));
        Assert.Equal(1, (await _d.DispatchAsync()).Sent);
        Assert.Equal(0, (await Reconciler().RunAsync()).Mismatch);
        await using var verify = _f.NewDb();
        Assert.Equal(CellStatus.Shipped, (await verify.Cells.SingleAsync(c => c.Id == ids[0])).Status);
        Assert.True(await verify.CellHistory.AnyAsync(h => h.Type == CellEventType.Shipped && h.Detail == "SHP001"));
    }
}

/// <summary>HttpErpClient 응답 해석: 계약 위반 4xx 는 재시도하지 않고 REJECTED 로(→ 실패 큐).</summary>
public class HttpErpClientStatusTests
{
    private sealed class Fixed(System.Net.HttpStatusCode code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(code));
    }

    private static Mes.Infrastructure.Integration.HttpErpClient Client(System.Net.HttpStatusCode code) =>
        new(new HttpClient(new Fixed(code)) { BaseAddress = new Uri("http://erp.test/") });

    private static readonly ErpInventoryMovementDto Mv = new("M1", "Receive", "CELL-P55", 1, "OUTSIDE", "F1-IN", DateTimeOffset.UnixEpoch, null);

    [Theory]
    [InlineData(System.Net.HttpStatusCode.BadRequest, "HTTP_400")]
    [InlineData(System.Net.HttpStatusCode.NotFound, "HTTP_404")]
    public async Task 계약위반_4xx는_REJECTED(System.Net.HttpStatusCode code, string err)
    {
        var ack = await Client(code).SendInventoryMovementAsync(Mv);
        Assert.Equal(("M1", "REJECTED", err), (ack.MessageId, ack.Status, ack.ErrorCode));
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable)]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests)]
    [InlineData(System.Net.HttpStatusCode.RequestTimeout)]
    public async Task 일시장애_코드는_재시도_예외(System.Net.HttpStatusCode code) =>
        await Assert.ThrowsAsync<ErpUnavailableException>(() => Client(code).SendInventoryMovementAsync(Mv));
}
