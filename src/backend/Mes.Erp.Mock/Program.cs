using Mes.Contracts;
using Mes.Erp.Mock;

// 가상 ERP(26단계). 개인 프로젝트 / 가상 공장 — 실제 ERP 제품을 흉내내지 않는 최소 인터페이스.
// 실행: dotnet run --project src/backend/Mes.Erp.Mock  (기본 http://localhost:5080)
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(_ => new ErpSimulator(() => DateTimeOffset.UtcNow));
builder.Services.AddProblemDetails();
var app = builder.Build();

app.Use(async (ctx, next) =>
{
    var erp = ctx.RequestServices.GetRequiredService<ErpSimulator>();
    if (ctx.Request.Path.StartsWithSegments("/erp/v1/_admin")) { await next(); return; }
    if (erp.Faults.LatencyMs > 0) await Task.Delay(erp.Faults.LatencyMs, ctx.RequestAborted);
    try
    {
        erp.Gate();
    }
    catch (ErpFaultException)
    {
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await ctx.Response.WriteAsJsonAsync(new { error = "ERP_UNAVAILABLE" });
        return;
    }
    await next();
});

var v1 = app.MapGroup("/erp/v1");

// IF-01 생산오더(MES 가 커서로 가져감)
v1.MapGet("/work-orders", (long? cursor, ErpSimulator erp) =>
{
    var list = erp.OrdersChangedAfter(cursor ?? 0);
    return Results.Ok(new ErpWorkOrderPage(list.Select(o => o.ToDto()).ToList(), list.Count == 0 ? cursor ?? 0 : list[^1].Version));
});
v1.MapGet("/work-orders/{no}", (string no, ErpSimulator erp) => erp.GetOrder(no) is { } o ? Results.Ok(o.ToDto()) : Results.NotFound());

// IF-02 생산 실적
v1.MapPost("/production-reports", (ErpProductionReportDto r, ErpSimulator erp) => AckResult(erp.ReceiveProduction(r)));
v1.MapGet("/production-reports/{erpOrderNo}", (string erpOrderNo, ErpSimulator erp) =>
    erp.GetProduction(erpOrderNo) is { } p ? Results.Ok(p) : Results.NotFound());

// IF-03 재고 이동
v1.MapPost("/inventory-movements", (ErpInventoryMovementDto m, ErpSimulator erp) => AckResult(erp.ReceiveMovement(m)));

// IF-04 재고 조회(대사)
v1.MapGet("/stock", (string? item, ErpSimulator erp) => Results.Ok(erp.Stock(item)));

// 관리(데모·테스트): 오더 발행/취소, 장애 주입, ERP 수동 조정, 수신 로그
var admin = v1.MapGroup("/_admin");
admin.MapPost("/work-orders", (ErpWorkOrderDto d, ErpSimulator erp) =>
{
    try
    {
        return Results.Ok(erp.CreateOrder(d.ErpOrderNo, d.ItemCode, d.Quantity, d.DueDate, d.LineCode).ToDto());
    }
    catch (InvalidOperationException e)
    {
        return Results.Problem(e.Message, statusCode: 409);
    }
});
admin.MapPost("/work-orders/{no}/cancel", (string no, ErpSimulator erp) =>
{
    try
    {
        return Results.Ok(erp.CancelOrder(no).ToDto());
    }
    catch (KeyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (InvalidOperationException e)
    {
        return Results.Problem(e.Message, statusCode: 409);
    }
});
admin.MapPost("/faults", (ErpFaults f, ErpSimulator erp) =>
{
    erp.SetFaults(f);
    return Results.Ok(erp.Faults);
});
admin.MapPost("/stock-adjust", (ErpManualAdjust a, ErpSimulator erp) =>
{
    erp.ManualAdjust(a.ItemCode, a.Location, a.Delta);
    return Results.Ok(erp.Stock(a.ItemCode));
});
admin.MapGet("/messages", (int? take, ErpSimulator erp) => Results.Ok(erp.Messages(take ?? 200)));

app.Run();

static IResult AckResult(ErpAck ack) => ack.Status switch
{
    "REJECTED" => Results.UnprocessableEntity(ack),
    _ => Results.Ok(ack), // ACCEPTED, DUPLICATE, STALE
};

public sealed record ErpManualAdjust(string ItemCode, string Location, int Delta);

/// <summary>WebApplicationFactory 용.</summary>
public partial class Program;
