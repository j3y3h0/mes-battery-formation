using Mes.Application.Abstractions;
using Mes.Application.Planning;
using Mes.Domain.MasterData;
using Mes.Domain.Planning;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

/// <summary>B-2: 화성 대기 트레이 배정 제안. 제안만 하고 아무것도 바꾸지 않는다.</summary>
public class ApsServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private sealed class SpyPlanner : IApsPlanner
    {
        public ApsProblem? Seen { get; private set; }

        public (ApsPlan Plan, string Note) Propose(ApsProblem problem)
        {
            Seen = problem;
            return (FifoDispatcher.Plan(problem), "spy");
        }
    }

    [Fact]
    public async Task 대기_트레이를_충방전기에_배정한_제안을_내고_상태는_바꾸지_않는다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0401", wo, MesFixture.CellIds("CF1261241", 3)));
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0402", wo, MesFixture.CellIds("CF1261242", 3)));
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0403", wo, MesFixture.CellIds("CF1261243", 3)));
        await using (var db = _f.NewDb())
        {
            // T0403 은 CHG-01 에서 화성 중
            var onCharger = MesFixture.CellIds("CF1261243", 3);
            foreach (var c in await db.Cells.Include(c => c.History).Where(c => onCharger.Contains(c.Id)).ToListAsync())
                c.Start(OperationCodes.Formation, new ProcessContext("CHG-01", "T0403", 1, null, null), _f.Clock.UtcNow);
            await db.SaveChangesAsync();
        }
        _f.Clock.Advance(TimeSpan.FromMinutes(10));

        await using var read = _f.NewDb();
        var before = (await read.Cells.AsNoTracking().Select(c => new { c.Id, c.Status, c.CurrentTrayId }).OrderBy(c => c.Id).ToListAsync(),
            await read.CellHistory.CountAsync(), await read.AuditEntries.CountAsync(), await read.OutboxMessages.CountAsync());
        var spy = new SpyPlanner();
        var p = await new ApsService(read, _f.Clock, new FixedCurrentUser(Users.Supervisor), spy).ProposeAsync();

        Assert.False(read.ChangeTracker.HasChanges());
        Assert.Empty(read.ChangeTracker.Entries());
        var after = (await read.Cells.AsNoTracking().Select(c => new { c.Id, c.Status, c.CurrentTrayId }).OrderBy(c => c.Id).ToListAsync(),
            await read.CellHistory.CountAsync(), await read.AuditEntries.CountAsync(), await read.OutboxMessages.CountAsync());
        Assert.Equal(before.Item1, after.Item1);
        Assert.Equal((before.Item2, before.Item3, before.Item4), (after.Item2, after.Item3, after.Item4));

        Assert.Equal(["T0401", "T0402"], p.Lines.Select(l => l.TrayId).Order());
        Assert.All(p.Lines, l => Assert.True(l.Start >= _f.Clock.UtcNow.AddMinutes(-10)));
        Assert.Equal("spy", p.Note);
        Assert.Equal(FifoDispatcher.Name, p.Method);
        var problem = spy.Seen!;
        Assert.Equal(4, problem.Chargers.Count);
        var running = Assert.Single(problem.Chargers.Single(c => c.Id == "CHG-01").Running);
        Assert.Equal("T0403", running.TrayId);
        Assert.InRange(running.End, 370, 390); // 시작 10분 전 + 표준 6.5 h
        Assert.All(problem.Jobs, j => Assert.Equal((0, 710), (j.Release, j.Due))); // 10분 전 도착: 시작은 지금부터, 납기는 실제 도착 + 12 h
        Assert.Contains(p.Assumptions, a => a.Contains("제안만", StringComparison.Ordinal));
        Assert.Equal(2, p.Compare.Count);
    }

    [Fact]
    public async Task 기본_계획기는_장기_대기_예약_규칙이고_대기가_없으면_빈_제안()
    {
        var empty = await new ApsService(_f.NewDb(), _f.Clock, new FixedCurrentUser(Users.Supervisor)).ProposeAsync();
        Assert.Empty(empty.Lines);
        Assert.Equal(GreedyDispatcher.ReservedName(RulePlanner.ReserveAfterMinutes), empty.Method);
        Assert.Equal("규칙 기반(솔버 미사용)", empty.Note);
    }
}
