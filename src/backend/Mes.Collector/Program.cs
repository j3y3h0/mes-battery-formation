using Mes.Collector.Agent;
using Mes.Collector.Channels;
using Mes.Collector.Configuration;
using Mes.Collector.MesApi;
using Mes.Domain.Common;

// 수집기(EAP, 19단계). 사용: dotnet run --project src/backend/Mes.Collector -- [설정 파일 경로]
var path = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "config", "collector.F1.json");
var cfg = CollectorConfig.Load(path);
var mesUrl = Environment.GetEnvironmentVariable("MES_BASE_URL") ?? cfg.MesBaseUrl;
using var http = new HttpClient { BaseAddress = new Uri(mesUrl), Timeout = TimeSpan.FromMilliseconds(cfg.RequestTimeoutMs) };
var token = Environment.GetEnvironmentVariable("MES_COLLECTOR_TOKEN"); // 서비스 계정 토큰(커밋 금지, 환경변수로만)
if (!string.IsNullOrEmpty(token)) http.DefaultRequestHeaders.Authorization = new("Bearer", token);
var mes = new HttpMesGateway(http);
var sink = new DirectSink(mes);
var agents = cfg.Equipment.Select(e =>
{
    IEquipmentChannel ch = e.Protocol switch
    {
        "modbus" => new ModbusEquipmentChannel(e, cfg.TagMapFor(e)),
        _ => throw new NotSupportedException($"{e.Id}: 프로토콜 {e.Protocol} 미지원"),
    };
    return new EquipmentAgent(e.Id, e.Type, ch, sink, mes, SystemClock.Instance, cfg.OfflineAfterFailures)
    {
        Log = m => Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {m}"),
    };
}).ToList();
Console.WriteLine($"collector: {agents.Count} equipment → {mesUrl}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var loops = agents.Select(async a =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(cfg.PollIntervalMs));
    try
    {
        while (await timer.WaitForNextTickAsync(cts.Token)) await a.PollOnceAsync(cts.Token);
    }
    catch (OperationCanceledException)
    {
    }
});
await Task.WhenAll(loops);
