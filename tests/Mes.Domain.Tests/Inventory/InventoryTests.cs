using Mes.Domain.Common;
using Mes.Domain.Inventory;
using Mes.Domain.Tracking;

namespace Mes.Domain.Tests.Inventory;

public class InventoryLedgerTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private const string Item = "CELL-P55";
    private static int _seq;

    private static InventoryMovement Mv(MovementType t, int q, string from, string to, string? reason = null, string? key = null) =>
        new(key ?? $"K{Interlocked.Increment(ref _seq)}", t, Item, q, from, to, T, "tester", "WO-1", reason);

    private static InventoryLedger Flow()
    {
        var l = new InventoryLedger();
        l.Post(Mv(MovementType.Receive, 100, Locations.Outside, Locations.Incoming));
        l.Post(Mv(MovementType.Issue, 96, Locations.Incoming, Locations.Wip));
        l.Post(Mv(MovementType.ProductionReceipt, 90, Locations.Wip, Locations.FinishedGoods(Grade.A)));
        l.Post(Mv(MovementType.Scrap, 2, Locations.Wip, Locations.Scrap, "DF-GRD-NG"));
        l.Post(Mv(MovementType.Ship, 50, Locations.FinishedGoods(Grade.A), Locations.Outside));
        return l;
    }

    [Fact]
    public void 정상_흐름의_재고와_불변식()
    {
        var l = Flow();
        Assert.Equal(4, l.OnHand(Item, Locations.Incoming));
        Assert.Equal(4, l.OnHand(Item, Locations.Wip));
        Assert.Equal(40, l.OnHand(Item, "FG-A"));
        Assert.Equal(2, l.OnHand(Item, Locations.Scrap));
        Assert.True(l.InvariantHolds());
        // 외부 경계는 원장에 남지 않는다: 입고 1줄 + 투입 2 + 생산입고 2 + 폐기 2 + 불출 1
        Assert.Equal(8, l.Transactions.Count);
    }

    [Fact]
    public void 같은_이동키는_한번만_반영된다_멱등()
    {
        var l = new InventoryLedger();
        var m = Mv(MovementType.Receive, 10, Locations.Outside, Locations.Incoming, key: "ERP-RCV-1");
        Assert.True(l.Post(m));
        Assert.False(l.Post(m));
        Assert.Equal(10, l.OnHand(Item, Locations.Incoming));
    }

    [Fact]
    public void 재고보다_많이_뺄_수_없다()
    {
        var l = Flow();
        var ex = Assert.Throws<DomainException>(() => l.Post(Mv(MovementType.Ship, 41, "FG-A", Locations.Outside)));
        Assert.Equal("inv_insufficient", ex.Code);
        Assert.True(l.InvariantHolds());
    }

    [Theory]
    [InlineData(MovementType.Receive, Locations.Incoming, Locations.Wip)]
    [InlineData(MovementType.Issue, Locations.Outside, Locations.Wip)]
    [InlineData(MovementType.ProductionReceipt, Locations.Wip, Locations.Scrap)]
    [InlineData(MovementType.Ship, Locations.Wip, Locations.Outside)]
    [InlineData(MovementType.Scrap, Locations.Incoming, Locations.Scrap)]
    public void 허용되지_않은_경로는_거부(MovementType t, string from, string to)
    {
        var l = Flow();
        Assert.Equal("inv_route", Assert.Throws<DomainException>(() => l.Post(Mv(t, 1, from, to, "R"))).Code);
    }

    [Fact]
    public void 폐기와_조정은_사유_필수_수량은_양수_같은위치_금지()
    {
        var l = Flow();
        Assert.Equal("inv_reason_required", Assert.Throws<DomainException>(() => l.Post(Mv(MovementType.Scrap, 1, Locations.Wip, Locations.Scrap))).Code);
        Assert.Throws<DomainException>(() => l.Post(Mv(MovementType.Receive, 0, Locations.Outside, Locations.Incoming)));
        Assert.Equal("inv_same_location", Assert.Throws<DomainException>(() => l.Post(Mv(MovementType.Adjust, 1, Locations.Wip, Locations.Wip, "ADJ"))).Code);
        Assert.True(l.Post(Mv(MovementType.Adjust, 1, Locations.Wip, Locations.Outside, "ADJ-COUNT")));
        Assert.Equal(3, l.OnHand(Item, Locations.Wip));
    }

    /// <summary>
    /// 불변식 테스트: 시드 기반 무작위 이동 1만 건(일부는 규칙 위반으로 거부) 후에도
    /// 모든 (품목, 위치)에서 현재고 = 원장 합계, 현재고 ≥ 0.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void 무작위_이동_후에도_현재고는_원장합계와_같고_음수가_없다(int seed)
    {
        var r = new SeededRandom(seed);
        var l = new InventoryLedger();
        var types = Enum.GetValues<MovementType>();
        var grades = new[] { Grade.A, Grade.B, Grade.C };
        int accepted = 0, rejected = 0, duplicates = 0;
        for (var i = 0; i < 10_000; i++)
        {
            var t = types[r.Next(0, types.Length)];
            var fg = Locations.FinishedGoods(grades[r.Next(0, 3)]);
            var (from, to) = t switch
            {
                MovementType.Receive => (Locations.Outside, Locations.Incoming),
                MovementType.Issue => (Locations.Incoming, Locations.Wip),
                MovementType.ProductionReceipt => (Locations.Wip, fg),
                MovementType.Scrap => (Locations.Wip, Locations.Scrap),
                MovementType.Ship => (fg, Locations.Outside),
                _ => (Locations.Wip, Locations.Outside),
            };
            var key = r.NextDouble() < 0.05 && i > 0 ? $"S{seed}-{i - 1}" : $"S{seed}-{i}"; // 5% 는 직전 키 재전송
            try
            {
                if (l.Post(new InventoryMovement(key, t, Item, r.Next(1, 40), from, to, T, "fuzz", null, "R"))) accepted++;
                else duplicates++;
            }
            catch (DomainException) { rejected++; }
        }
        Assert.True(l.InvariantHolds());
        Assert.True(accepted > 1000 && rejected > 100 && duplicates > 10, $"{accepted}/{rejected}/{duplicates}");
    }
}

public class ProductionResultTests
{
    [Fact]
    public void 등급별_양품과_사유별_불량을_집계한다()
    {
        var p = new ProductionResult("WO-1", "2026-12-01/D");
        Assert.Null(p.Yield);
        p.AddGood(Grade.A, 90);
        p.AddGood(Grade.B, 5);
        p.AddDefect("DF-CAP-01", 3);
        p.AddDefect("DF-CAP-01");
        p.AddDefect("DF-IR-01");
        Assert.Equal(95, p.Good);
        Assert.Equal(5, p.Defect);
        Assert.Equal(0.95, p.Yield!.Value, 9);
        Assert.Equal(4, p.DefectsByReason["DF-CAP-01"]);
        Assert.Throws<DomainException>(() => p.AddGood(Grade.NG));
        Assert.Throws<DomainException>(() => p.AddDefect(""));
        Assert.Throws<DomainException>(() => p.AddGood(Grade.A, 0));
    }
}
