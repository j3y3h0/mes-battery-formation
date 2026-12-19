using Mes.Contracts;
using Mes.Api.Security;
using Mes.Application.Audit;
using Mes.Application.Integration;
using Mes.Application.Inventory;
using Mes.Application.MasterData;
using Mes.Application.Monitoring;
using Mes.Application.Performance;
using Mes.Application.Persistence;
using Mes.Application.Quality;
using Mes.Application.Reporting;
using Mes.Application.Shopfloor;
using Mes.Application.Terminals;
using Mes.Application.Tracking;
using Mes.Application.WorkOrders;
using Mes.Domain.MasterData;
using Mes.Domain.Performance;
using Mes.Domain.Security;
using Mes.Domain.Tracking;

namespace Mes.Api.Endpoints;

/// <summary>
/// 화면용 API. 권한은 두 겹: 엔드포인트 정책(RequirePermission, 역할-권한 표에서 생성)으로 빨리 거르고,
/// 서비스 안의 User.Ensure 가 최종 판단(단말·배치 등 다른 진입점도 같은 규칙).
/// </summary>
public static class ShopfloorEndpoints
{
    public static void MapShopfloor(this IEndpointRouteBuilder app)
    {
        var v = app.MapGroup("/api/v1");

        v.MapGet("/dashboard", (DashboardService s, CancellationToken ct) => s.GetAsync(ct)).RequirePermission(Permission.ViewDashboard).WithTags("현황판");
        v.MapGet("/twin", (TwinService s, CancellationToken ct) => s.GetAsync(ct)).RequirePermission(Permission.ViewDashboard).WithTags("현황판"); // B-5 디지털 트윈

        // ---- 작업지시 ----
        var wo = v.MapGroup("/work-orders").WithTags("작업지시").RequirePermission(Permission.ViewDashboard);
        wo.MapGet("/", (WorkOrderService s, string? status, int? page, int? pageSize, CancellationToken ct) => s.ListAsync(status, page ?? 1, pageSize ?? 50, ct));
        wo.MapGet("/{no}", (string no, WorkOrderService s, CancellationToken ct) => s.GetAsync(no, ct));
        wo.MapPost("/{no}/release", (string no, WorkOrderService s, CancellationToken ct) => s.ReleaseAsync(no, ct));
        wo.MapPost("/{no}/start", (string no, WorkOrderService s, CancellationToken ct) => s.StartAsync(no, ct));
        wo.MapPost("/{no}/complete", (string no, WorkOrderService s, CancellationToken ct) => s.CompleteAsync(no, ct));
        wo.MapPost("/{no}/reopen", (string no, WorkOrderService s, CancellationToken ct) => s.ReopenAsync(no, ct));
        wo.MapPost("/{no}/close", (string no, WorkOrderService s, CancellationToken ct) => s.CloseAsync(no, ct));
        wo.MapPost("/{no}/cancel", (string no, WorkOrderService s, CancellationToken ct) => s.CancelAsync(no, ct));
        wo.MapPost("/{no}/split", (string no, SplitRequest r, WorkOrderService s, CancellationToken ct) => s.SplitAsync(no, r.Qty, ct));
        wo.MapPost("/{no}/correct-output", (string no, CorrectOutputRequest r, WorkOrderService s, CancellationToken ct) => s.CorrectOutputAsync(no, r.Good, r.Defect, r.Reason, ct));

        // ---- 트레이·셀 추적 ----
        var tr = v.MapGroup("").WithTags("추적").RequirePermission(Permission.ViewDashboard);
        tr.MapPost("/trays", (TrayReceiveRequest r, TrackingService s, CancellationToken ct) => s.ReceiveTrayAsync(r, ct)).RequirePermission(Permission.ScanTray);
        tr.MapGet("/trays/{trayId}/cells", (string trayId, TrackingService s, CancellationToken ct) => s.GetTrayCellsAsync(trayId, ct));
        tr.MapPost("/trays/{trayId}/start", (string trayId, StartOperationRequest r, TrackingService s, CancellationToken ct) =>
            s.StartOperationAsync(trayId, r.OperationCode, r.EquipmentId, r.RecipeCode, r.RecipeVersion, ct)).RequirePermission(Permission.ScanTray);
        tr.MapPost("/trays/{trayId}/complete", (string trayId, CompleteOperationRequest r, TrackingService s, CancellationToken ct) =>
            s.CompleteOperationAsync(trayId, r.OperationCode,
                r.ValuesBySlot?.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, double>)kv.Value), ct)).RequirePermission(Permission.ScanTray);
        tr.MapPost("/trays/{trayId}/grade", (string trayId, GradeRequest r, TrackingService s, CancellationToken ct) => s.GradeTrayAsync(trayId, r.EquipmentId, ct)).RequirePermission(Permission.ScanTray);
        tr.MapPost("/trays/{trayId}/unload", async (string trayId, TrackingService s, CancellationToken ct) =>
        {
            await s.UnloadTrayAsync(trayId, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.ScanTray);
        tr.MapGet("/cells/{cellId}", (string cellId, TrackingService s, CancellationToken ct) => s.GetCellAsync(cellId, ct));
        tr.MapGet("/cells/{cellId}/trace", (string cellId, TrackingService s, CancellationToken ct) => s.TraceBackwardAsync(cellId, ct));
        tr.MapGet("/trace/forward", (TrackingService s, string? equipmentId, string? recipeCode, int? recipeVersion, string? trayId, string? operationCode,
                DateTimeOffset? from, DateTimeOffset? to, int? limit, CancellationToken ct) =>
            s.TraceForwardAsync(new ForwardTraceQuery(equipmentId, recipeCode, recipeVersion, trayId, operationCode, from, to), limit ?? 10_000, ct));
        tr.MapPost("/cells/hold", async (CellsRequest r, TrackingService s, CancellationToken ct) =>
        {
            await s.HoldAsync(r.CellIds, r.Reason, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.HoldRelease);
        tr.MapPost("/cells/release", async (CellsRequest r, TrackingService s, CancellationToken ct) =>
        {
            await s.ReleaseAsync(r.CellIds, r.Reason, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.HoldRelease);
        tr.MapPost("/cells/{cellId}/rework", async (string cellId, ReworkRequest r, TrackingService s, CancellationToken ct) =>
        {
            await s.ReworkAsync(cellId, r.ToOperation, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.ReworkCell);
        tr.MapPost("/cells/{cellId}/scrap", async (string cellId, ScrapRequest r, TrackingService s, CancellationToken ct) =>
        {
            await s.ScrapAsync(cellId, r.ReasonCode, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.ScrapCell);

        // ---- 알람·비가동 ----
        var al = v.MapGroup("/alarms").WithTags("알람").RequirePermission(Permission.ViewDashboard);
        al.MapGet("/active", (AlarmService s, bool? includeChildren, CancellationToken ct) => s.GetActiveAsync(includeChildren ?? false, ct));
        al.MapGet("/history", (AlarmService s, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => s.GetHistoryAsync(from, to, ct));
        al.MapGet("/metrics", (AlarmService s, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => s.GetMetricsAsync(from, to, ct));
        al.MapPost("/{id:guid}/ack", (Guid id, AlarmService s, CancellationToken ct) => s.AcknowledgeAsync(id, ct)).RequirePermission(Permission.AcknowledgeAlarm);
        al.MapPost("/{id:guid}/action", (Guid id, NoteRequest r, AlarmService s, CancellationToken ct) => s.RecordActionAsync(id, r.Note, ct)).RequirePermission(Permission.RecordAlarmAction);

        // ---- 현장 단말 스테이션(30단계) ----
        var st = v.MapGroup("/stations").WithTags("단말").RequirePermission(Permission.ViewDashboard);
        st.MapGet("/{equipmentId}", (string equipmentId, StationService s, CancellationToken ct) => s.GetAsync(equipmentId, ct));
        st.MapPost("/{equipmentId}/track-in", (string equipmentId, StationScanRequest r, StationService s, CancellationToken ct) => s.TrackInAsync(equipmentId, r, ct))
            .RequirePermission(Permission.ScanTray);
        st.MapPost("/{equipmentId}/track-out", (string equipmentId, StationScanRequest r, StationService s, CancellationToken ct) => s.TrackOutAsync(equipmentId, r, ct))
            .RequirePermission(Permission.ScanTray);

        // ---- 단말 배포·버전·원격 설정(31단계) ----
        var term = v.MapGroup("/terminals").WithTags("단말 배포");
        term.MapGet("/version", (string terminalId, string? current, TerminalService s, CancellationToken ct) => s.CheckVersionAsync(terminalId, current, ct))
            .AllowAnonymous(); // 로그인 전 확인(읽기 전용, 기록 없음)
        term.MapPost("/{terminalId}/check-in", (string terminalId, TerminalCheckInRequest r, TerminalService s, CancellationToken ct) => s.CheckInAsync(terminalId, r, ct))
            .RequirePermission(Permission.ViewDashboard);
        var termAdmin = term.MapGroup("").RequirePermission(Permission.ManageTerminals);
        termAdmin.MapGet("/", (TerminalService s, CancellationToken ct) => s.ListAsync(ct));
        termAdmin.MapGet("/stats", (TerminalService s, CancellationToken ct) => s.StatsAsync(ct));
        termAdmin.MapPut("/{terminalId}/config", (string terminalId, UpdateTerminalConfigRequest r, TerminalService s, CancellationToken ct) => s.UpdateConfigAsync(terminalId, r, ct));
        termAdmin.MapGet("/releases", (TerminalService s, CancellationToken ct) => s.ListReleasesAsync(ct));
        termAdmin.MapPost("/releases", (PublishReleaseRequest r, TerminalService s, CancellationToken ct) => s.PublishAsync(r, ct));
        termAdmin.MapPost("/releases/{version}/promote", (string version, PromoteReleaseRequest r, TerminalService s, CancellationToken ct) => s.PromoteAsync(version, r, ct));
        termAdmin.MapPost("/releases/{version}/minimum", (string version, ReasonRequest r, TerminalService s, CancellationToken ct) => s.SetMinimumAsync(version, r.Reason, ct));
        termAdmin.MapPost("/releases/{version}/withdraw", (string version, ReasonRequest r, TerminalService s, CancellationToken ct) => s.WithdrawAsync(version, r.Reason, ct));

        var dt = v.MapGroup("/downtime").WithTags("비가동").RequirePermission(Permission.ViewDashboard);
        dt.MapGet("/pending", (DowntimeService s, string? equipmentId, CancellationToken ct) => s.GetPendingAsync(equipmentId, ct));
        dt.MapGet("/", (DowntimeService s, DateTimeOffset from, DateTimeOffset to, string? equipmentId, CancellationToken ct) => s.ListAsync(from, to, equipmentId, ct));
        dt.MapGet("/metrics", (DowntimeService s, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => s.GetMetricsAsync(from, to, ct));
        dt.MapGet("/pareto", (DowntimeService s, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => s.GetParetoAsync(from, to, ct));
        dt.MapPost("/{id:guid}/reason", (Guid id, DowntimeReasonRequest r, DowntimeService s, CancellationToken ct) => s.RecordReasonAsync(id, r.ReasonCode, r.Comment, ct))
            .RequirePermission(Permission.RecordDowntimeReason);

        // ---- 성과·품질 ----
        var oee = v.MapGroup("/oee").WithTags("OEE").RequirePermission(Permission.ViewDashboard);
        oee.MapGet("/current", (OeeService s, CancellationToken ct) => s.CurrentShiftAsync(ct));
        oee.MapGet("/shift", (OeeService s, DateOnly date, string shift, CancellationToken ct) => s.ForShiftAsync(date, shift, ct));
        oee.MapGet("/window", (OeeService s, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            s.ForWindowAsync($"{from:O}~{to:O}", new Interval(from, to), ct));

        // APS 제안(B-2): 조회 전용 — 계획을 돌려줄 뿐 상태를 바꾸지 않는다(적용은 단말 트랙인)
        v.MapGet("/aps/proposal", (Mes.Application.Planning.ApsService s, CancellationToken ct) => s.ProposeAsync(ct))
            .WithTags("APS").RequirePermission(Permission.ViewDashboard);

        // 예지보전 정비 권고(B-4): 조회 전용, 알람이 아님(알람 표·등급·중복 억제와 별개, 저장 안 함)
        v.MapGet("/maintenance/advice", (Mes.Application.Maintenance.PredictiveMaintenanceService s, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
            s.AdviseAsync(from, to, ct)).WithTags("예지보전").RequirePermission(Permission.ViewDashboard);

        var spc = v.MapGroup("/spc").WithTags("SPC").RequirePermission(Permission.ViewDashboard);
        spc.MapGet("/characteristics", (SpcService s, CancellationToken ct) => s.GetCharacteristicsAsync(ct));
        spc.MapGet("/charts/{code}", (string code, SpcService s, int? last, CancellationToken ct) => s.GetChartAsync(code, last ?? 100, ct));
        spc.MapGet("/charts/{code}/capability", (string code, SpcService s, int? last, double? lsl, double? usl, CancellationToken ct) =>
            s.GetCapabilityAsync(code, last ?? 50, lsl, usl, ct));
        spc.MapPost("/charts/{code}/samples", (string code, SpcSampleRequest r, SpcService s, CancellationToken ct) => s.AddSampleAsync(code, r.Values, r.Source, ct))
            .RequirePermission(Permission.HoldRelease);
        spc.MapPost("/charts/{code}/limits", (string code, SpcService s, CancellationToken ct) => s.EstablishLimitsAsync(code, ct)).RequirePermission(Permission.ManageGradingCriteria);
        spc.MapGet("/recommendations", (SpcService s, bool? openOnly, CancellationToken ct) => s.GetRecommendationsAsync(openOnly ?? true, ct));
        spc.MapPost("/recommendations/{id:guid}/accept", (Guid id, SpcService s, CancellationToken ct) => s.AcceptAsync(id, ct)).RequirePermission(Permission.HoldRelease);
        spc.MapPost("/recommendations/{id:guid}/dismiss", (Guid id, ReasonRequest r, SpcService s, CancellationToken ct) => s.DismissAsync(id, r.Reason, ct))
            .RequirePermission(Permission.HoldRelease);

        // ---- 기준정보·레시피 ----
        var md = v.MapGroup("").WithTags("기준정보").RequirePermission(Permission.ViewDashboard);
        md.MapGet("/equipment", (MasterDataService s, CancellationToken ct) => s.GetEquipmentAsync(ct));
        md.MapPut("/equipment/{id}/ideal-cycle", (string id, IdealCycleRequest r, MasterDataService s, CancellationToken ct) => s.UpdateIdealCycleTimeAsync(id, r.Minutes, r.Reason, ct))
            .RequirePermission(Permission.EditMasterData);
        md.MapGet("/reason-codes", (MasterDataService s, ReasonCategory? category, CancellationToken ct) => s.GetReasonCodesAsync(category, ct));
        md.MapGet("/recipes", (MasterDataService s, CancellationToken ct) => s.GetRecipesAsync(ct));
        md.MapGet("/recipes/{code}", (string code, MasterDataService s, CancellationToken ct) => s.GetRecipeAsync(code, ct));
        md.MapPost("/recipes", (CreateRecipeRequest r, MasterDataService s, CancellationToken ct) => s.CreateRecipeAsync(r.Code, r.OperationCode, r.ItemCode, ct))
            .RequirePermission(Permission.AuthorRecipe);
        md.MapPost("/recipes/{code}/drafts", (string code, DraftRequest r, MasterDataService s, CancellationToken ct) => s.CreateDraftAsync(code, r.ChangeNote, r.Parameters, ct))
            .RequirePermission(Permission.AuthorRecipe);
        md.MapPut("/recipes/{code}/versions/{version:int}", (string code, int version, UpdateDraftRequest r, MasterDataService s, CancellationToken ct) =>
            s.UpdateDraftAsync(code, version, r.Parameters, ct)).RequirePermission(Permission.AuthorRecipe);
        md.MapPost("/recipes/{code}/versions/{version:int}/submit", async (string code, int version, MasterDataService s, CancellationToken ct) =>
        {
            await s.SubmitAsync(code, version, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.AuthorRecipe);
        md.MapPost("/recipes/{code}/versions/{version:int}/approve", async (string code, int version, MasterDataService s, CancellationToken ct) =>
        {
            await s.ApproveAsync(code, version, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.ApproveRecipe);
        md.MapPost("/recipes/{code}/versions/{version:int}/reject", async (string code, int version, ReasonRequest r, MasterDataService s, CancellationToken ct) =>
        {
            await s.RejectAsync(code, version, r.Reason, ct);
            return Results.NoContent();
        }).RequirePermission(Permission.ApproveRecipe);

        // ---- 재고·리포트·감사 ----
        v.MapGet("/inventory/stock", (InventoryService s, CancellationToken ct) => s.GetStockAsync(ct)).RequirePermission(Permission.ViewDashboard).WithTags("재고");
        v.MapGet("/reports/daily", (IDailySummaryBuilder b, Mes.Domain.Common.IClock c, DateOnly day, CancellationToken ct) => b.BuildAsync(day, c.UtcNow, ct))
            .RequirePermission(Permission.ViewDashboard).WithTags("리포트");
        v.MapGet("/audit", (AuditQueryService s, string? entityType, string? entityKey, string? actor, DateTimeOffset? from, DateTimeOffset? to, int? page, int? pageSize,
                CancellationToken ct) => s.SearchAsync(new AuditQuery(entityType, entityKey, actor, from, to, page ?? 1, pageSize ?? 50), ct))
            .RequirePermission(Permission.ViewAudit).WithTags("감사");

        // ---- ERP 연동 운영 ----
        var erp = v.MapGroup("/erp").WithTags("ERP 연동").RequirePermission(Permission.ManageIntegration);
        erp.MapGet("/shipment-orders", (long? cursor, IErpClient client, CancellationToken ct) => client.GetShipmentsAsync(cursor ?? 0, ct));
        erp.MapPost("/shipment-orders/{no}/ship", async (string no, ShipmentScan scan, IErpClient client, ShipmentService service, CancellationToken ct) =>
        {
            var order = await client.GetShipmentAsync(no, ct);
            if (order is null || order.ShipmentNo != no) return Results.NotFound();
            var posted = await service.ScanAsync(order, scan.CellId, ct);
            return Results.Ok(new { posted });
        });
        erp.MapGet("/outbox", (OutboxAdminService s, OutboxStatus? status, int? take, CancellationToken ct) => s.ListAsync(status, take ?? 200, ct));
        erp.MapGet("/outbox/stats", (OutboxAdminService s, CancellationToken ct) => s.StatsAsync(ct));
        erp.MapPost("/outbox/{id:guid}/requeue", (Guid id, ReasonRequest r, OutboxAdminService s, CancellationToken ct) => s.RequeueAsync(id, r.Reason, ct));
        erp.MapPost("/outbox/{id:guid}/resolve", (Guid id, ReasonRequest r, OutboxAdminService s, CancellationToken ct) => s.ResolveAsync(id, r.Reason, ct));
        erp.MapPost("/reconciliation", async (StockReconciliationService s, CancellationToken ct) =>
        {
            var r = await s.RunAsync(ct);
            return new { r.RunAt, r.Ok, r.InFlight, r.Mismatch, r.Lines, Markdown = r.ToMarkdown() };
        });
        erp.MapGet("/reconciliation/latest", async (Mes.Application.Abstractions.IMesDbContext db, CancellationToken ct) =>
        {
            var last = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.MaxAsync(
                db.StockReconciliationLines.Select(l => (DateTimeOffset?)l.RunAt), ct);
            if (last is null) return Results.NoContent();
            var lines = db.StockReconciliationLines.Where(l => l.RunAt == last).OrderBy(l => l.ItemCode).ThenBy(l => l.Location).ToList();
            var r = new StockReconciliationReport(last.Value, lines);
            return Results.Ok(new { r.RunAt, r.Ok, r.InFlight, r.Mismatch, r.Lines, Markdown = r.ToMarkdown() });
        });
    }
}
