using System.Net;
using System.Net.Sockets;
using Mes.Collector.Agent;
using Mes.Collector.Channels;
using Mes.Collector.Configuration;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Equipment.OpcUa;
using Mes.Equipment.Protocols.Modbus;
using Mes.Equipment.Simulator.Plant;
using Mes.Equipment.Simulator.Plc;

namespace Mes.Collector.Tests;

/// <summary>
/// 21단계: 같은 시드·같은 시나리오를 Modbus 채널과 OPC UA 채널로 각각 수집해, MES 로 간 이벤트가 완전히 같은지 비교한다.
/// 프로토콜이 바뀌어도 수집기 로직(번역·핸드셰이크·멱등 키)은 같아야 한다는 IEquipmentChannel 추상화의 검증.
/// </summary>
[Trait("Category", "OpcUa")]
public class ProtocolEquivalenceTests
{
    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static PlantOptions Options() => new()
    {
        Seed = 7,
        Equipment = PlcOptions.F1Line().Select(o => o.EquipmentId == "CHG-01"
            ? o with { FaultRatePerHour = 0.5, MicroStopRatePerHour = 1.0, ClockSkew = TimeSpan.FromSeconds(45) }
            : o with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).ToList(),
    };

    private static async Task<List<string>> RunAsync(Func<VirtualPlc, Task<(IEquipmentChannel Channel, IAsyncDisposable Server)>> open)
    {
        var clock = new ManualClock(SimHarness.T0);
        var plant = new PlantSimulator(Options(), clock.UtcNow);
        var (channel, server) = await open(plant["CHG-01"]);
        await using var _ = server;
        await using var __ = channel;
        var mes = new FakeMes();
        var agent = new EquipmentAgent("CHG-01", "Charger", channel, new DirectSink(mes), mes, clock);
        for (var i = 1; i <= 3; i++) plant.EnqueueTray($"T{i:D4}");
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var end = clock.UtcNow.AddHours(16);
        while (clock.UtcNow < end)
        {
            clock.Advance(TimeSpan.FromMinutes(5));
            plant.Tick(clock.UtcNow);
            Assert.True(await agent.PollOnceAsync(cts.Token), "폴링 실패");
            plant.Tick(clock.UtcNow);
        }
        Assert.NotEmpty(mes.Of("CHG-01", EquipmentEventType.CycleCompleted));
        return mes.Events.Select(Describe).Concat(mes.PermitRequests.Select(p => $"PERMIT {p.TrayId} {p.RecipeCode} v{p.RecipeVersion} {string.Join(",", p.Setpoints.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}")).ToList();
    }

    private static string Describe(EquipmentEventDto e) =>
        $"{e.IdempotencyKey}|{e.Type}|{e.OccurredAt:O}|{e.EquipmentTime:O}|{e.State}|{e.AlarmCode}|{e.CycleCounter}|{e.TrayId}|" +
        string.Join(";", (e.Cells ?? Array.Empty<CellValues>()).Select(c => $"{c.Slot}:" + string.Join(",", c.Values.OrderBy(v => v.Key).Select(v => $"{v.Key}={v.Value:R}"))));

    [Fact]
    public async Task Modbus와_OPC_UA_채널은_같은_시나리오에서_같은_MES_이벤트를_만든다()
    {
        var cfg = CollectorConfig.Load(Path.Combine(AppContext.BaseDirectory, "config", "collector.F1.json"));
        var ep = cfg.Equipment.Single(e => e.Id == "CHG-01");
        var map = cfg.TagMapFor(ep);

        var viaModbus = await RunAsync(plc =>
        {
            var server = new ModbusTcpServer(plc.Bank, 0);
            server.Start();
            return Task.FromResult<(IEquipmentChannel, IAsyncDisposable)>((new ModbusEquipmentChannel(ep with { Port = server.Port }, map), server));
        });

        var pki = Path.Combine(AppContext.BaseDirectory, "test-pki");
        var viaOpcUa = await RunAsync(async plc =>
        {
            var port = FreePort();
            var server = await PlcOpcUaServer.StartAsync(new Dictionary<string, IRegisterBankReader> { ["CHG-01"] = new RegisterBankAdapter(plc.Bank) }, port, Path.Combine(pki, "server"));
            return (new OpcUaEquipmentChannel(ep with { Protocol = "opcua", Endpoint = server.Url }, map, Path.Combine(pki, "client")), server);
        });

        Assert.True(viaModbus.Count > 20, $"이벤트 {viaModbus.Count}건");
        Assert.Contains(viaModbus, l => l.Contains("|AlarmRaised|", StringComparison.Ordinal));
        Assert.Equal(viaModbus, viaOpcUa);
    }
}
