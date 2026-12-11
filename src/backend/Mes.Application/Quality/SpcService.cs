using System.Globalization;
using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Application.Persistence;
using Mes.Domain.Common;
using Mes.Domain.Quality;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Quality;

public sealed record SpcPointDto(DateTimeOffset At, double Mean, double Range, string? Signals);

public sealed record SpcChartDto(string Code, string Measure, string EquipmentId, int SubgroupSize, double? CenterX, double? UclX, double? LclX,
    double? CenterR, double? UclR, IReadOnlyList<SpcPointDto> Points);

public sealed record HoldRecommendationDto(Guid Id, string CharacteristicCode, string? Source, string Rule, string Description,
    DateTimeOffset FirstAt, DateTimeOffset At, string Status, int AffectedCells, string? DecidedBy);

/// <summary>
/// SPC 유스케이스(15단계). OCV/IR 측정 트레이에서 부분군을 자동 추출 → 판정 → 홀드 권고.
/// 권고 수락 시 해당 설비에서 이상 구간(FirstAt~At)에 측정된 셀을 정방향 추적해 일괄 홀드.
/// </summary>
public sealed class SpcService : AppServiceBase
{
    private const int ReplayWindow = 200;
    private readonly IIdGenerator _ids;

    public SpcService(IMesDbContext db, IClock clock, ICurrentUser user, IIdGenerator ids) : base(db, clock, user) => _ids = ids;

    /// <summary>트레이 측정 결과에서 부분군(앞 n개 셀) 추출. SaveChanges 는 호출자.</summary>
    public async Task<IReadOnlyList<SpcSignal>> SampleFromTrayAsync(string equipmentId, IReadOnlyList<CellMeasurementSummary> cells, CancellationToken ct = default)
    {
        var chars = await Db.SpcCharacteristics.Where(c => c.EquipmentId == equipmentId).ToListAsync(ct);
        var signals = new List<SpcSignal>();
        foreach (var ch in chars)
        {
            var values = cells.Select(c => Pick(c, ch.Measure)).Where(v => v is not null).Select(v => v!.Value).Take(ch.SubgroupSize).ToList();
            if (values.Count < ch.SubgroupSize) continue;
            signals.AddRange(await AddSampleCoreAsync(ch, values, equipmentId, ct));
        }
        return signals;
    }

    public async Task<IReadOnlyList<SpcSignal>> AddSampleAsync(string code, IReadOnlyList<double> values, string? source, CancellationToken ct = default)
    {
        var ch = await Db.SpcCharacteristics.SingleOrDefaultAsync(c => c.Code == code, ct) ?? throw new NotFoundException("SPC 특성", code);
        var s = await AddSampleCoreAsync(ch, values, source, ct);
        await Db.SaveChangesAsync(ct);
        return s;
    }

    private async Task<IReadOnlyList<SpcSignal>> AddSampleCoreAsync(SpcCharacteristic ch, IReadOnlyList<double> values, string? source, CancellationToken ct)
    {
        var sg = new Subgroup(Now, values, source);
        var sample = new SpcSample
        {
            CharacteristicCode = ch.Code, At = Now, Mean = sg.Mean, Range = sg.Range, Source = source,
            ValuesCsv = string.Join(";", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture))),
        };
        Db.SpcSamples.Add(sample);
        if (ch.CenterX is null) return Array.Empty<SpcSignal>(); // 관리한계 산출 전(Phase I 데이터 수집 중)

        var limits = new XbarRLimits(ch.SubgroupSize, ch.CenterX.Value, ch.UclX!.Value, ch.LclX!.Value, ch.CenterR!.Value, ch.UclR!.Value, ch.LclR!.Value);
        var monitor = new SpcMonitor(ch.Code, limits);
        var history = await Db.SpcSamples.AsNoTracking().Where(x => x.CharacteristicCode == ch.Code)
            .OrderByDescending(x => x.Id).Take(ReplayWindow).ToListAsync(ct);
        foreach (var h in history.OrderBy(x => x.Id))
            monitor.Add(new Subgroup(h.At, ParseCsv(h.ValuesCsv), h.Source));
        var signals = monitor.Add(sg);
        if (signals.Count > 0)
        {
            sample.Signals = string.Join(",", signals.Select(s => s.Rule));
            foreach (var sig in signals)
            {
                var rec = monitor.ToHoldRecommendation(sig, Now);
                Db.HoldRecommendations.Add(new HoldRecommendation
                {
                    Id = _ids.NewId(), CharacteristicCode = ch.Code, Source = rec.Source, Rule = rec.Rule.ToString(),
                    Description = rec.Description, FirstAt = rec.FirstAt, At = rec.At,
                });
            }
        }
        return signals;
    }

    /// <summary>Phase I: 최근 부분군으로 관리한계 확정(품질 권한).</summary>
    public async Task<SpcChartDto> EstablishLimitsAsync(string code, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageGradingCriteria);
        var ch = await Db.SpcCharacteristics.SingleOrDefaultAsync(c => c.Code == code, ct) ?? throw new NotFoundException("SPC 특성", code);
        var samples = await Db.SpcSamples.AsNoTracking().Where(s => s.CharacteristicCode == code).OrderByDescending(s => s.Id).Take(25).ToListAsync(ct);
        var limits = XbarRLimits.FromBaseline(samples.OrderBy(s => s.Id).Select(s => new Subgroup(s.At, ParseCsv(s.ValuesCsv))).ToList());
        var before = new { ch.CenterX, ch.UclX, ch.LclX };
        (ch.CenterX, ch.UclX, ch.LclX, ch.CenterR, ch.UclR, ch.LclR) = (limits.CenterX, limits.UclX, limits.LclX, limits.CenterR, limits.UclR, limits.LclR);
        Audit("SpcCharacteristic", code, AuditAction.Update, before, new { ch.CenterX, ch.UclX, ch.LclX });
        await Db.SaveChangesAsync(ct);
        return await GetChartAsync(code, 100, ct);
    }

    public async Task<SpcChartDto> GetChartAsync(string code, int last = 100, CancellationToken ct = default)
    {
        var ch = await Db.SpcCharacteristics.AsNoTracking().SingleOrDefaultAsync(c => c.Code == code, ct) ?? throw new NotFoundException("SPC 특성", code);
        var pts = await Db.SpcSamples.AsNoTracking().Where(s => s.CharacteristicCode == code).OrderByDescending(s => s.Id).Take(last).ToListAsync(ct);
        return new SpcChartDto(ch.Code, ch.Measure, ch.EquipmentId, ch.SubgroupSize, ch.CenterX, ch.UclX, ch.LclX, ch.CenterR, ch.UclR,
            pts.OrderBy(p => p.Id).Select(p => new SpcPointDto(p.At, p.Mean, p.Range, p.Signals)).ToList());
    }

    public async Task<IReadOnlyList<string>> GetCharacteristicsAsync(CancellationToken ct = default) =>
        await Db.SpcCharacteristics.AsNoTracking().OrderBy(c => c.Code).Select(c => c.Code).ToListAsync(ct);

    public async Task<IReadOnlyList<HoldRecommendationDto>> GetRecommendationsAsync(bool openOnly, CancellationToken ct = default)
    {
        var q = Db.HoldRecommendations.AsNoTracking();
        if (openOnly) q = q.Where(r => r.Status == HoldRecommendationStatus.Open);
        return (await q.ToListAsync(ct)).OrderByDescending(r => r.At).Select(ToDto).ToList();
    }

    /// <summary>권고 수락 → 이상 구간에 해당 설비에서 측정된 셀 홀드.</summary>
    public async Task<HoldRecommendationDto> AcceptAsync(Guid id, CancellationToken ct = default)
    {
        User.Ensure(Permission.HoldRelease);
        var rec = await Db.HoldRecommendations.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("홀드 권고", id);
        if (rec.Status != HoldRecommendationStatus.Open) throw new DomainException("recommendation_decided", "이미 처리된 권고입니다.");
        var ch = await Db.SpcCharacteristics.SingleAsync(c => c.Code == rec.CharacteristicCode, ct);
        var from = rec.FirstAt.AddMinutes(-1);
        var to = rec.At.AddMinutes(1);
        var cellIds = await Db.CellHistory.Where(h => h.EquipmentId == ch.EquipmentId && h.Type == CellEventType.Started && h.At >= from && h.At <= to)
            .Select(h => h.CellId).Distinct().ToListAsync(ct);
        var cells = await Db.Cells.Include(c => c.History).Where(c => cellIds.Contains(c.Id)).ToListAsync(ct);
        foreach (var c in cells.Where(c => c.Status is not (CellStatus.Scrapped or CellStatus.Finished)))
            c.Hold($"SPC {rec.Rule} ({rec.CharacteristicCode})", User.UserId, Now);
        rec.Status = HoldRecommendationStatus.Accepted;
        rec.DecidedBy = User.UserId;
        rec.DecidedAt = Now;
        rec.AffectedCells = cells.Count;
        Audit("HoldRecommendation", id.ToString(), AuditAction.Approve, new { Status = "Open" }, new { Status = "Accepted", rec.AffectedCells });
        await Db.SaveChangesAsync(ct);
        return ToDto(rec);
    }

    public async Task<HoldRecommendationDto> DismissAsync(Guid id, string reason, CancellationToken ct = default)
    {
        User.Ensure(Permission.HoldRelease);
        var rec = await Db.HoldRecommendations.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("홀드 권고", id);
        rec.Status = HoldRecommendationStatus.Dismissed;
        rec.DecidedBy = User.UserId;
        rec.DecidedAt = Now;
        Audit("HoldRecommendation", id.ToString(), AuditAction.Reject, new { Status = "Open" }, new { Status = "Dismissed" }, reason);
        await Db.SaveChangesAsync(ct);
        return ToDto(rec);
    }

    private static double? Pick(CellMeasurementSummary c, string measure) => measure switch
    {
        "IrMilliOhm" => c.IrMilliOhm,
        "Ocv1V" => c.Ocv1V,
        "CapacityAh" => c.CapacityAh,
        _ => null,
    };

    private static double[] ParseCsv(string csv) => csv.Split(';').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();

    private static HoldRecommendationDto ToDto(HoldRecommendation r) =>
        new(r.Id, r.CharacteristicCode, r.Source, r.Rule, r.Description, r.FirstAt, r.At, r.Status.ToString(), r.AffectedCells, r.DecidedBy);
}
