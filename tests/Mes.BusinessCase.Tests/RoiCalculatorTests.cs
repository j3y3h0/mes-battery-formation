using Mes.BusinessCase;

namespace Mes.BusinessCase.Tests;

public class RoiCalculatorTests
{
    private static readonly RoiAssumptions A = new();

    [Fact]
    public void 충방전기_시간당_셀수는_베이x셀_나누기_사이클() =>
        Assert.Equal(8 * 32 / 6.5, A.ChargerCellsPerHour, 6);

    [Fact]
    public void AS01_일보자동화_손계산과_같다()
    {
        // 40/60 × 2 × 365 × 30,000 = 14,600,000
        Assert.Equal(14_600_000m, RoiCalculator.DailyReportAutomation(A).AnnualSaving);
    }

    [Fact]
    public void AS05_레시피인터록_손계산과_같다()
    {
        // 2 × 2000 × (0.3 × 25,000 + 300) = 2 × 2000 × 7,800 = 31,200,000
        Assert.Equal(31_200_000m, RoiCalculator.RecipeInterlock(A).AnnualSaving);
    }

    [Fact]
    public void AS04_역추적_손계산과_같다()
    {
        // 36 × [(2.9 × 45,000) + (2560 × 300)] = 36 × (130,500 + 768,000) = 32,346,000
        Assert.Equal(32_346_000m, RoiCalculator.Traceability(A).AnnualSaving);
    }

    [Fact]
    public void AS07_AS08_AS09_손계산과_같다()
    {
        Assert.Equal(8_640_000m, RoiCalculator.InventoryReconciliation(A).AnnualSaving); // 16×12×45,000
        Assert.Equal(2_430_000m, RoiCalculator.TerminalDeployment(A).AnnualSaving);      // 12×4.5×45,000
        Assert.Equal(16_000_000m, RoiCalculator.RegressionDefects(A).AnnualSaving);      // 8×2,000,000
    }

    [Fact]
    public void 가정값이_0이면_효과도_0이다()
    {
        var zero = A with { RecipeMisconfigPerYear = 0, ClaimsPerYear = 0 };
        Assert.Equal(0m, RoiCalculator.RecipeInterlock(zero).AnnualSaving);
        Assert.Equal(0m, RoiCalculator.Traceability(zero).AnnualSaving);
    }

    [Fact]
    public void 순효과가_0이하이면_회수기간은_무한대()
    {
        var r = RoiCalculator.Calculate(A with { AnnualOperatingCost = 10_000_000_000m });
        Assert.True(double.IsPositiveInfinity(r.PaybackMonths));
    }

    [Fact]
    public void 합계는_개선별_합과_같고_NPV_는_할인된다()
    {
        var r = RoiCalculator.Calculate(A);
        Assert.Equal(r.Effects.Sum(e => e.AnnualSaving), r.TotalAnnualSaving);
        Assert.Equal(10, r.Effects.Count);
        Assert.True(r.NetPresentValue < (r.NetAnnualBenefit * 3) - A.InitialInvestment);
    }

    [Fact]
    public void ROI_문서의_표는_계산_코드_출력과_같다()
    {
        var doc = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "business", "ROI.md")).Replace("\r\n", "\n");
        var table = RoiCalculator.Calculate(A).ToMarkdownTable();
        Assert.Contains(table, doc);
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d!.FullName;
    }
}

public class SensitivityTests
{
    [Fact]
    public void 비가동_감소율이_0이어도_순효과는_양수다()
    {
        var r = RoiCalculator.Calculate(new RoiAssumptions { DowntimeReductionFromPareto = 0, CellContributionMargin = 3_500m });
        Assert.True(r.NetAnnualBenefit > 0);
    }

    [Fact]
    public void 민감도_표는_8행이고_ROI_문서에_있다()
    {
        var t = Sensitivity.ToMarkdownTable(new RoiAssumptions());
        Assert.Equal(2 + 8, t.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "Directory.Build.props"))) d = d.Parent;
        Assert.Contains(t, File.ReadAllText(Path.Combine(d.FullName, "docs", "business", "ROI.md")).Replace("\r\n", "\n"));
    }
}
