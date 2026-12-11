using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Tracking;

namespace Mes.Domain.Tests.Tracking;

public class CellTrackingTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Routing R = Routing.StandardFormation();
    private static ProcessContext Ctx(string eq, string? tray = "T0001", int? slot = 1, int? rv = null) =>
        new(eq, tray, slot, rv is null ? null : "RCP-FORM-P55", rv);

    private static Cell NewCell(string id = "CF1261201000001") => new(id, "CELL-P55", "WO-1", R, T);

    private static void Run(Cell c, string op, string eq, int h)
    {
        c.Start(op, Ctx(eq, rv: op == OperationCodes.Formation ? 1 : null), T.AddHours(h));
        c.Complete(op, R, T.AddHours(h + 1));
    }

    [Fact]
    public void 정상_흐름은_라우팅_순서대로_끝까지_간다()
    {
        var c = NewCell();
        Run(c, OperationCodes.Formation, "CHG-01", 0);
        Run(c, OperationCodes.Aging, "AGR-01", 2);
        Run(c, OperationCodes.Degas, "DEG-EXT", 80);
        Run(c, OperationCodes.OcvIr, "OCV-01", 82);
        c.Start(OperationCodes.Grading, Ctx("GRD-01"), T.AddHours(84));
        c.AssignGrade(Grade.A, "GC-v1", T.AddHours(84));
        c.CompleteGrading(R, T.AddHours(84.1));
        Assert.Equal(CellStatus.Finished, c.Status);
        Assert.Equal(Grade.A, c.Grade);
        Assert.Equal("GC-v1", c.GradingCriteriaVersion);
        Assert.Contains(c.DomainEvents, e => e is CellFinished);
        Assert.Equal(Enumerable.Range(1, c.History.Count), c.History.Select(h => h.Seq));
    }

    [Theory]
    [InlineData(OperationCodes.Aging)]
    [InlineData(OperationCodes.OcvIr)]
    [InlineData(OperationCodes.Grading)]
    public void 공정_건너뛰기는_금지(string op)
    {
        var c = NewCell();
        var ex = Assert.Throws<DomainException>(() => c.Start(op, Ctx("X"), T));
        Assert.Equal("cell_sequence", ex.Code);
    }

    [Fact]
    public void 끝난_공정을_다시_시작할_수_없고_진행중_중복_시작도_불가()
    {
        var c = NewCell();
        c.Start(OperationCodes.Formation, Ctx("CHG-01"), T);
        Assert.Equal("cell_in_process", Assert.Throws<DomainException>(() => c.Start(OperationCodes.Formation, Ctx("CHG-01"), T)).Code);
        c.Complete(OperationCodes.Formation, R, T.AddHours(6));
        Assert.Equal("cell_sequence", Assert.Throws<DomainException>(() => c.Start(OperationCodes.Formation, Ctx("CHG-02"), T)).Code);
        Assert.Equal("cell_not_in_operation", Assert.Throws<DomainException>(() => c.Complete(OperationCodes.Aging, R, T)).Code);
    }

    [Fact]
    public void 홀드중에는_시작_불가_해제후_가능_진행중_완료는_허용()
    {
        var c = NewCell();
        c.Start(OperationCodes.Formation, Ctx("CHG-01"), T);
        c.Hold("SPC 규칙1 위반", "qa.lee", T.AddHours(1));
        c.Hold("중복", "qa.lee", T.AddHours(1)); // 멱등
        Assert.Single(c.DomainEvents.OfType<CellHeld>());
        c.Complete(OperationCodes.Formation, R, T.AddHours(6));
        Assert.Equal("cell_on_hold", Assert.Throws<DomainException>(() => c.Start(OperationCodes.Aging, Ctx("AGR-01"), T)).Code);
        c.Release("qa.lee", T.AddHours(7), "재측정 정상");
        c.Start(OperationCodes.Aging, Ctx("AGR-01"), T.AddHours(8));
        Assert.Equal("cell_not_on_hold", Assert.Throws<DomainException>(() => c.Release("qa.lee", T, "")).Code);
    }

    [Fact]
    public void 리워크는_정의된_경로로_1회만()
    {
        var c = NewCell();
        Run(c, OperationCodes.Formation, "CHG-01", 0);
        Assert.Equal("cell_rework_path", Assert.Throws<DomainException>(() => c.Rework(OperationCodes.Formation, R, "sv", T)).Code);
        Run(c, OperationCodes.Aging, "AGR-01", 2);
        Run(c, OperationCodes.Degas, "DEG-EXT", 80);
        Run(c, OperationCodes.OcvIr, "OCV-01", 82);
        c.Rework(OperationCodes.Formation, R, "sv", T.AddHours(83));
        Assert.Equal(OperationCodes.Formation, c.NextOperation);
        Run(c, OperationCodes.Formation, "CHG-02", 84);
        Run(c, OperationCodes.Aging, "AGR-02", 86);
        Run(c, OperationCodes.Degas, "DEG-EXT", 160);
        Run(c, OperationCodes.OcvIr, "OCV-01", 162);
        Assert.Equal("cell_rework_limit", Assert.Throws<DomainException>(() => c.Rework(OperationCodes.Formation, R, "sv", T)).Code);
    }

    [Fact]
    public void 진행중에는_리워크_불가()
    {
        var c = NewCell();
        c.Start(OperationCodes.Formation, Ctx("CHG-01"), T);
        Assert.Equal("cell_rework_state", Assert.Throws<DomainException>(() => c.Rework(OperationCodes.Formation, R, "sv", T)).Code);
    }

    [Fact]
    public void 폐기는_종결_상태이고_이후_모든_조작_불가()
    {
        var c = NewCell();
        c.Scrap("DF-APP-01", "op1", T);
        Assert.Equal(CellStatus.Scrapped, c.Status);
        Assert.Equal("cell_terminal", Assert.Throws<DomainException>(() => c.Start(OperationCodes.Formation, Ctx("CHG-01"), T)).Code);
        Assert.Equal("cell_terminal", Assert.Throws<DomainException>(() => c.Hold("x", "y", T)).Code);
        Assert.Equal("cell_terminal", Assert.Throws<DomainException>(() => c.Scrap("x", "y", T)).Code);
    }

    [Fact]
    public void NG_등급은_그레이딩_완료시_폐기된다()
    {
        var c = NewCell();
        Run(c, OperationCodes.Formation, "CHG-01", 0);
        Run(c, OperationCodes.Aging, "AGR-01", 2);
        Run(c, OperationCodes.Degas, "DEG-EXT", 80);
        Run(c, OperationCodes.OcvIr, "OCV-01", 82);
        Assert.Equal("cell_no_grade", Assert.Throws<DomainException>(() => c.CompleteGrading(R, T)).Code);
        Assert.Equal("cell_not_grading", Assert.Throws<DomainException>(() => c.AssignGrade(Grade.A, "v", T)).Code);
        c.Start(OperationCodes.Grading, Ctx("GRD-01"), T.AddHours(84));
        c.AssignGrade(Grade.NG, "GC-v1", T.AddHours(84));
        c.CompleteGrading(R, T.AddHours(84.1));
        Assert.Equal(CellStatus.Scrapped, c.Status);
        Assert.Contains(c.DomainEvents, e => e is CellScrapped s && s.ReasonCode == "DF-GRD-NG");
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABC")]
    [InlineData("CF1-261201")]
    public void 잘못된_셀ID_거부(string id) => Assert.Throws<DomainException>(() => Cell.ValidateId(id));
}

public class TrayTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 트레이는_재사용되며_과거_매핑을_시점으로_조회할_수_있다()
    {
        var tray = new Tray("T0001", 4);
        tray.Load(new[] { ("C000001", 1), ("C000002", 2) }, T);
        tray.UnloadAll(T.AddHours(6));
        tray.Load(new[] { ("C000009", 1) }, T.AddHours(7));
        Assert.Equal(new[] { "C000001", "C000002" }, tray.At(T.AddHours(1)).Select(l => l.CellId));
        Assert.Equal(new[] { "C000009" }, tray.At(T.AddHours(8)).Select(l => l.CellId));
        Assert.Empty(tray.At(T.AddHours(6.5)));
        Assert.Equal(3, tray.Loads.Count); // 삭제 없이 누적
    }

    [Fact]
    public void 적재_규칙()
    {
        var tray = new Tray("T0002", 2);
        Assert.Equal("tray_capacity", Assert.Throws<DomainException>(() => tray.Load(new[] { ("A00001", 1), ("A00002", 2), ("A00003", 2) }, T)).Code);
        Assert.Equal("tray_slot", Assert.Throws<DomainException>(() => tray.Load(new[] { ("A00001", 3) }, T)).Code);
        Assert.Equal("tray_slot_dup", Assert.Throws<DomainException>(() => tray.Load(new[] { ("A00001", 1), ("A00002", 1) }, T)).Code);
        Assert.Equal("tray_cell_dup", Assert.Throws<DomainException>(() => tray.Load(new[] { ("A00001", 1), ("A00001", 2) }, T)).Code);
        Assert.Equal("tray_empty", Assert.Throws<DomainException>(() => tray.UnloadAll(T)).Code);
        tray.Load(new[] { ("A00001", 1) }, T);
        Assert.Equal("tray_not_empty", Assert.Throws<DomainException>(() => tray.Load(new[] { ("A00002", 2) }, T)).Code);
        tray.MoveTo("CHG-01/BAY3");
        Assert.Equal("CHG-01/BAY3", tray.Location);
        tray.UnloadAll(T);
        Assert.Null(tray.Location);
    }
}

public class TraceabilityTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Routing R = Routing.StandardFormation();

    private static Cell Through(string id, string charger, int recipeVersion, string tray, double h)
    {
        var c = new Cell(id, "CELL-P55", "WO-1", R, T);
        c.Start(OperationCodes.Formation, new ProcessContext(charger, tray, 1, "RCP-FORM-P55", recipeVersion), T.AddHours(h));
        c.Complete(OperationCodes.Formation, R, T.AddHours(h + 6));
        c.Start(OperationCodes.Aging, new ProcessContext("AGR-01", tray, 1, null, null), T.AddHours(h + 7));
        return c;
    }

    [Fact]
    public void 역방향_추적은_설비_레시피_트레이를_돌려준다()
    {
        var c = Through("C000001", "CHG-03", 2, "T0042", 0);
        var steps = Traceability.Backward(c.History);
        Assert.Equal(2, steps.Count);
        Assert.Equal(("CHG-03", 2, "T0042"), (steps[0].EquipmentId, steps[0].RecipeVersion, steps[0].TrayId));
        Assert.Equal(T.AddHours(6), steps[0].CompletedAt);
        Assert.Null(steps[1].CompletedAt); // 진행 중인 에이징
    }

    [Fact]
    public void 정방향_추적은_원인_조건으로_영향_셀을_찾는다()
    {
        var cells = new[]
        {
            Through("C000001", "CHG-01", 1, "T0001", 0),
            Through("C000002", "CHG-01", 2, "T0002", 10),
            Through("C000003", "CHG-02", 2, "T0003", 10),
            Through("C000004", "CHG-01", 2, "T0004", 30),
        };
        var all = cells.SelectMany(c => c.History).ToList();
        Assert.Equal(new[] { "C000002", "C000004" }, Traceability.Forward(all, new ForwardTraceQuery(EquipmentId: "CHG-01", RecipeVersion: 2)));
        Assert.Equal(new[] { "C000002" }, Traceability.Forward(all, new ForwardTraceQuery(EquipmentId: "CHG-01", From: T.AddHours(5), To: T.AddHours(20), OperationCode: OperationCodes.Formation)));
        Assert.Equal(new[] { "C000003" }, Traceability.Forward(all, new ForwardTraceQuery(TrayId: "T0003", RecipeCode: "RCP-FORM-P55")));
    }

    [Fact]
    public void 리워크한_셀은_같은_공정이_두번_나온다()
    {
        var c = new Cell("C000005", "CELL-P55", "WO-1", R, T);
        foreach (var (op, eq) in new[] { (OperationCodes.Formation, "CHG-01"), (OperationCodes.Aging, "AGR-01"), (OperationCodes.Degas, "DEG-EXT"), (OperationCodes.OcvIr, "OCV-01") })
        {
            c.Start(op, new ProcessContext(eq, "T1", 1, null, null), T);
            c.Complete(op, R, T);
        }
        c.Rework(OperationCodes.Formation, R, "sv", T);
        c.Start(OperationCodes.Formation, new ProcessContext("CHG-04", "T2", 5, null, null), T);
        c.Complete(OperationCodes.Formation, R, T);
        var steps = Traceability.Backward(c.History);
        Assert.Equal(new[] { "CHG-01", "CHG-04" }, steps.Where(s => s.OperationCode == OperationCodes.Formation).Select(s => s.EquipmentId));
    }
}
