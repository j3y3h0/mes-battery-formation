using System.Globalization;
using Mes.Application.Abstractions;
using Mes.Application.Integration;
using Mes.Application.Persistence;
using Mes.Application.WorkOrders;
using Mes.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Mes.Api.Hosting;

public sealed class ErpOptions
{
    /// <summary>가상 ERP 주소(예: http://localhost:5080/). 비우면 ERP 연동 작업을 띄우지 않는다.</summary>
    public string? BaseUrl { get; set; }
    public int WorkOrderSyncSeconds { get; set; } = 30;
    public int OutboxDispatchSeconds { get; set; } = 5;
    public string ReconciliationAtLocal { get; set; } = "07:30"; // 생산일(08:00) 시작 전
    public string? ApiKey { get; set; }
    public int TimeoutSeconds { get; set; } = 10;
}

/// <summary>
/// 주기 작업 공통: 한 회차 실패는 로그만 남기고 다음 회차에 다시(작업 자체가 재시도·실패 큐를 가진다).
/// 회차마다 새 DI 범위 → 새 DbContext(오래 살아 있는 컨텍스트의 추적 누적 방지).
/// </summary>
public abstract class PeriodicWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeSpan _interval;
    protected PeriodicWorker(IServiceScopeFactory scopes, TimeSpan interval, ILogger log)
    {
        _scopes = scopes;
        _interval = interval;
        Log = log;
    }

    protected ILogger Log { get; }

    protected abstract Task RunOnceAsync(IServiceProvider sp, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        do
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (ErpUnavailableException e)
            {
                Log.LogWarning("{Worker}: ERP 일시 장애 — 다음 회차에 재시도 ({Message})", GetType().Name, e.Message);
            }
#pragma warning disable CA1031 // 주기 작업은 어떤 예외로도 멈추면 안 된다(로그 후 다음 회차)
            catch (Exception e)
#pragma warning restore CA1031
            {
                Log.LogError(e, "{Worker} 회차 실패", GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed class ErpWorkOrderSyncWorker(IServiceScopeFactory s, ErpOptions o, ILogger<ErpWorkOrderSyncWorker> log)
    : PeriodicWorker(s, TimeSpan.FromSeconds(o.WorkOrderSyncSeconds), log)
{
    protected override async Task RunOnceAsync(IServiceProvider sp, CancellationToken ct)
    {
        var sync = new ErpWorkOrderSync(sp.GetRequiredService<IErpClient>(), sp.GetRequiredService<Func<IMesDbContext>>(),
            db => new WorkOrderService(db, sp.GetRequiredService<IClock>(), new FixedCurrentUser(Mes.Domain.Security.UserContext.System), sp.GetRequiredService<IIdGenerator>()),
            sp.GetRequiredService<IClock>());
        var r = await sync.SyncAsync(ct);
        if (r.Received > 0) Log.LogInformation("ERP 오더 동기화: 수신 {Received}, 신규 {Created}, 취소 {Cancelled}, 실패 {Failures}", r.Received, r.Created, r.Cancelled, r.Failures.Count);
    }
}

public sealed class OutboxDispatchWorker(IServiceScopeFactory s, ErpOptions o, ILogger<OutboxDispatchWorker> log)
    : PeriodicWorker(s, TimeSpan.FromSeconds(o.OutboxDispatchSeconds), log)
{
    protected override async Task RunOnceAsync(IServiceProvider sp, CancellationToken ct)
    {
        var r = await sp.GetRequiredService<OutboxDispatcher>().DispatchAsync(ct);
        if (r.Sent + r.Retrying + r.DeadLettered > 0)
            Log.LogInformation("아웃박스: 전송 {Sent}, 재시도 대기 {Retrying}, 실패 큐 {Dead}, 막힘 {Blocked}", r.Sent, r.Retrying, r.DeadLettered, r.Blocked);
    }
}

public sealed class StockReconciliationWorker(IServiceScopeFactory s, ErpOptions o, ILogger<StockReconciliationWorker> log)
    : PeriodicWorker(s, TimeSpan.FromMinutes(1), log)
{
    public const string LastRunKey = "erp.reconciliation.last-day";
    private readonly TimeOnly _at = TimeOnly.Parse(o.ReconciliationAtLocal, CultureInfo.InvariantCulture);

    protected override async Task RunOnceAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<IMesDbContext>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var state = await db.IntegrationStates.SingleOrDefaultAsync(x => x.Key == LastRunKey, ct);
        var last = state is null ? (DateOnly?)null : DateOnly.ParseExact(state.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!DailySchedule.IsDue(now, _at, last)) return;

        var report = await sp.GetRequiredService<StockReconciliationService>().RunAsync(ct);
        if (state is null) db.IntegrationStates.Add(state = new IntegrationState { Key = LastRunKey });
        state.Value = DailySchedule.LocalDay(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        state.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        Log.Log(report.Mismatch > 0 ? LogLevel.Warning : LogLevel.Information,
            "재고 대사: 일치 {Ok}, 전송 중 {InFlight}, 불일치 {Mismatch}", report.Ok, report.InFlight, report.Mismatch);
    }
}

/// <summary>ERP 미설정일 때: 호출하면 '일시 장애' 와 같게 취급(503).</summary>
public sealed class UnconfiguredErpClient : IErpClient
{
    private static ErpUnavailableException Ex() => new("ERP 연동이 설정되지 않았습니다(Mes:Erp:BaseUrl).");
    public Task<Mes.Contracts.ErpShipmentPage> GetShipmentsAsync(long cursor, CancellationToken ct = default) => throw Ex();
    public Task<Mes.Contracts.ErpShipmentOrderDto?> GetShipmentAsync(string no, CancellationToken ct = default) => throw Ex();
    public Task<Mes.Contracts.ErpWorkOrderPage> GetWorkOrdersAsync(long cursor, CancellationToken ct = default) => throw Ex();
    public Task<Mes.Contracts.ErpAck> SendProductionReportAsync(Mes.Contracts.ErpProductionReportDto report, CancellationToken ct = default) => throw Ex();
    public Task<Mes.Contracts.ErpAck> SendInventoryMovementAsync(Mes.Contracts.ErpInventoryMovementDto movement, CancellationToken ct = default) => throw Ex();
    public Task<IReadOnlyList<Mes.Contracts.ErpStockDto>> GetStockAsync(string? itemCode, CancellationToken ct = default) => throw Ex();
}
