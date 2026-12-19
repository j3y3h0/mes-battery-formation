using Mes.Contracts;
using Mes.Domain.WorkOrders;
using Mes.Infrastructure.Integration;

// 전용 로컬 데모 인스턴스에서만 실행한다. 저장소 없이 실제 도메인과 HTTP 계약을 검증한다.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var baseUri = new Uri(builder.Configuration["ErpUrl"] ?? "http://127.0.0.1:5188/");
if (!baseUri.IsLoopback) throw new InvalidOperationException("로컬 ERP 전용");
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = baseUri };
var erp = new HttpErpClient(http);
const string id = "DEMO01";
var feed = await erp.GetWorkOrdersAsync(0);
var order = feed.Orders.Single(o => o.ErpOrderNo == id && o.Status == "RELEASED" && o.Quantity == 10);
if ((await erp.GetWorkOrdersAsync(feed.NextCursor)).Orders.Count != 0)
    throw new InvalidOperationException("커서 중복");
var at = new DateTimeOffset(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);
var wo = WorkOrder.FromErp($"WO-{id}", id, order.ItemCode, "FORMATION", order.LineCode, order.Quantity, order.DueDate, at);
wo.Release(at);
wo.Start(at);
wo.RecordOutput(9, 1);
wo.Complete(at);

void Check(ErpAck ack, string status)
{
    if (ack.Status != status) throw new InvalidOperationException($"{ack.MessageId} {ack.Status} {ack.ErrorCode}");
    Console.WriteLine($"{ack.MessageId} {ack.Status} {ack.ErrorCode}");
}
Task<ErpAck> Move(string type, int qty, string from, string to) =>
    erp.SendInventoryMovementAsync(new($"INV:{id}:{type}", type, wo.ItemCode, qty, from, to, at, id));

var rejected = await Move("Issue", 10, "F1-IN", "F1-WIP");
Check(rejected, "REJECTED");
if (rejected.ErrorCode != "NEGATIVE_STOCK") throw new InvalidOperationException("거절 사유 불일치");
Check(await Move("Receive", 10, "OUTSIDE", "F1-IN"), "ACCEPTED");
Check(await Move("Issue", 10, "F1-IN", "F1-WIP"), "ACCEPTED");
Check(await Move("Issue", 10, "F1-IN", "F1-WIP"), "DUPLICATE");
Check(await Move("ProductionReceipt", 9, "F1-WIP", "FG-A"), "ACCEPTED");
Check(await Move("Scrap", 1, "F1-WIP", "SCRAP"), "ACCEPTED");
var report = new ErpProductionReportDto($"PRD:{id}:9:1", id, wo.No, wo.ItemCode, wo.GoodQty, wo.DefectQty,
    new Dictionary<string,int> { ["A"] = 9 }, at);
Check(await erp.SendProductionReportAsync(report), "ACCEPTED");
Check(await erp.SendProductionReportAsync(report with {MessageId = "PRD:OLD", ReportedAt = at.AddHours(-1)}), "STALE");
wo.Close(at);
var stock = await erp.GetStockAsync(wo.ItemCode);
if (stock.Single(s => s.Location == "FG-A").Quantity != 9 || stock.Single(s => s.Location == "SCRAP").Quantity != 1)
    throw new InvalidOperationException("대사 불일치");
app.MapGet("/api/v1/work-orders/WO-DEMO01", () => new {wo.No, wo.ErpOrderNo, wo.ItemCode, wo.GoodQty, wo.DefectQty, Status = wo.Status.ToString()});
app.Run("http://127.0.0.1:5189");
