using System.Diagnostics;
using System.Globalization;
using System.Net;
using Mes.Domain.Common;
using Mes.Equipment.Protocols.Modbus;
using Mes.Equipment.Simulator;
using Mes.Equipment.Simulator.Plant;

// 가상 F1 라인(18단계). 설비마다 Modbus TCP 서버 1개(포트 = base + 오프셋). 시뮬레이션 시각 = 시작 시각 + 실경과 × speed.
var opts = SimulatorArgs.Parse(args);
var start = opts.Start is null ? SystemClock.Instance.UtcNow : DateTimeOffset.Parse(opts.Start, CultureInfo.InvariantCulture);
var plant = new PlantSimulator(opts.ToPlantOptions(), start);
var bind = Environment.GetEnvironmentVariable("SIM_BIND") is { } b ? IPAddress.Parse(b) : IPAddress.Loopback;
var servers = new List<ModbusTcpServer>();
foreach (var plc in plant.Plcs)
{
    var s = new ModbusTcpServer(plc.Bank, opts.BasePort + SimulatorArgs.PortOffset(plc.EquipmentId), bind);
    s.Start();
    servers.Add(s);
    Console.WriteLine($"{plc.EquipmentId,-7} modbus://{bind}:{s.Port}  ({plc.Options.Type}, capacity {plc.Options.Capacity})");
}
Mes.Equipment.OpcUa.PlcOpcUaServer? opcua = null;
if (opts.OpcUaPort > 0)
{
    var banks = plant.Plcs.Where(p => opts.OpcUaEquipment.Contains(p.EquipmentId))
        .ToDictionary(p => p.EquipmentId, p => (Mes.Equipment.OpcUa.IRegisterBankReader)new Mes.Equipment.OpcUa.RegisterBankAdapter(p.Bank));
    opcua = await Mes.Equipment.OpcUa.PlcOpcUaServer.StartAsync(banks, opts.OpcUaPort, Path.Combine(AppContext.BaseDirectory, "pki"));
    Console.WriteLine($"OPC UA  {opcua.Url}  ({string.Join(",", banks.Keys)})");
}
Console.WriteLine($"seed={opts.Seed} speed=x{opts.Speed} feed={(opts.FeedMinutes?.ToString(CultureInfo.InvariantCulture) ?? "off")}min autoAck={opts.AutoAck} start={start:O}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
if (opts.RunMinutes is { } rm) cts.CancelAfter(TimeSpan.FromMinutes(rm));
var sw = Stopwatch.StartNew();
var lastReport = TimeSpan.Zero;
try
{
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
    while (await timer.WaitForNextTickAsync(cts.Token))
    {
        var simNow = start + TimeSpan.FromTicks((long)(sw.Elapsed.Ticks * opts.Speed));
        plant.Tick(simNow);
        if (sw.Elapsed - lastReport >= TimeSpan.FromSeconds(10))
        {
            lastReport = sw.Elapsed;
            Console.WriteLine($"[{simNow:yyyy-MM-dd HH:mm}] " + string.Join(" ", plant.Plcs.Select(p => $"{p.EquipmentId}:{p.State}/{p.Jobs.Count}")) + $" shipped={plant.Shipped.Count}");
        }
    }
}
catch (OperationCanceledException)
{
}
foreach (var s in servers) await s.DisposeAsync();
if (opcua is not null) await opcua.DisposeAsync();
