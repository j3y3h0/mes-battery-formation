using System.Globalization;
using System.Text;
using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Contracts;
using Mes.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Integration;

public sealed record StockReconciliationReport(DateTimeOffset RunAt, IReadOnlyList<StockReconciliationLine> Lines)
{
    public int Ok => Lines.Count(l => l.Status == StockReconciliationService.Ok);
    public int InFlight => Lines.Count(l => l.Status == StockReconciliationService.InFlightStatus);
    public int Mismatch => Lines.Count(l => l.Status == StockReconciliationService.MismatchStatus);

    public string ToMarkdown()
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(c, $"# 재고 대사 {RunAt:yyyy-MM-dd HH:mm}Z — 일치 {Ok} · 전송 중 {InFlight} · 불일치 {Mismatch}\n\n");
        sb.Append("| 품목 | 위치 | MES | ERP | 전송 중 | 설명 안 됨 | 상태 |\n|---|---|---:|---:|---:|---:|---|\n");
        foreach (var l in Lines.OrderBy(l => l.Status == StockReconciliationService.Ok).ThenBy(l => l.ItemCode, StringComparer.Ordinal).ThenBy(l => l.Location, StringComparer.Ordinal))
            sb.Append(c, $"| {l.ItemCode} | {l.Location} | {l.MesQty} | {l.ErpQty} | {l.InFlightQty} | {l.UnexplainedQty} | {l.Status} |\n");
        return sb.ToString();
    }
}

/// <summary>
/// 일일 재고 대사(27단계, IF-04). MES 현재고 vs ERP 재고를 품목·위치별로 비교.
///   설명 안 되는 차이 = MES − (ERP + 전송 중)
///   전송 중 = 아직 ERP 에 반영 안 된 재고 이동 아웃박스(대기·재시도·실패 큐)의 효과
/// 상태: OK(같음) / IN_FLIGHT(차이가 전송 중으로 설명됨 — 기다리거나 실패 큐 처리) / MISMATCH(누군가 한쪽만 바꿨다 — 조사)
/// OUTSIDE(외부)는 양쪽 모두 재고 개념이 없어 제외. 결과는 StockReconciliationLine 으로 남긴다(추세·감사).
/// </summary>
public sealed class StockReconciliationService
{
    public const string Ok = "OK";
    public const string InFlightStatus = "IN_FLIGHT";
    public const string MismatchStatus = "MISMATCH";
    private const string Outside = "OUTSIDE";
    private readonly IMesDbContext _db;
    private readonly IErpClient _erp;
    private readonly IClock _clock;

    public StockReconciliationService(IMesDbContext db, IErpClient erp, IClock clock)
    {
        _db = db;
        _erp = erp;
        _clock = clock;
    }

    public async Task<StockReconciliationReport> RunAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var erp = await _erp.GetStockAsync(null, ct); // 먼저 ERP — 장애면 아무것도 저장하지 않는다
        var mes = await _db.StockBalances.AsNoTracking().Where(b => b.Location != Outside && b.Quantity != 0)
            .Select(b => new { b.ItemCode, b.Location, b.Quantity }).ToListAsync(ct);
        var pending = await _db.OutboxMessages.AsNoTracking()
            .Where(m => m.Type == OutboxTypes.InventoryMovement
                        && (m.Status == OutboxStatus.Pending || m.Status == OutboxStatus.Failed || m.Status == OutboxStatus.DeadLetter))
            .ToListAsync(ct);

        var inFlight = new Dictionary<(string, string), int>();
        void Add(string item, string loc, int q)
        {
            if (loc != Outside) inFlight[(item, loc)] = inFlight.GetValueOrDefault((item, loc)) + q;
        }
        foreach (var mv in pending.Select(OutboxWriter.Read<ErpInventoryMovementDto>))
        {
            Add(mv.ItemCode, mv.FromLocation, -mv.Quantity);
            Add(mv.ItemCode, mv.ToLocation, mv.Quantity);
        }

        var mesMap = mes.ToDictionary(x => (x.ItemCode, x.Location), x => x.Quantity);
        var erpMap = erp.Where(s => s.Location != Outside).ToDictionary(s => (s.ItemCode, s.Location), s => s.Quantity);
        var keys = mesMap.Keys.Concat(erpMap.Keys).Concat(inFlight.Where(kv => kv.Value != 0).Select(kv => kv.Key)).Distinct()
            .OrderBy(k => k.Item1, StringComparer.Ordinal).ThenBy(k => k.Item2, StringComparer.Ordinal);
        var lines = new List<StockReconciliationLine>();
        foreach (var k in keys)
        {
            int m = mesMap.GetValueOrDefault(k), e = erpMap.GetValueOrDefault(k), f = inFlight.GetValueOrDefault(k);
            var unexplained = m - (e + f);
            lines.Add(new StockReconciliationLine
            {
                RunAt = now, ItemCode = k.Item1, Location = k.Item2, MesQty = m, ErpQty = e, InFlightQty = f, UnexplainedQty = unexplained,
                Status = unexplained != 0 ? MismatchStatus : m == e ? Ok : InFlightStatus,
            });
        }
        _db.StockReconciliationLines.AddRange(lines);
        await _db.SaveChangesAsync(ct);
        return new StockReconciliationReport(now, lines);
    }
}
