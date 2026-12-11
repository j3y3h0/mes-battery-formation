using Mes.Equipment.Protocols;
using Mes.Equipment.Protocols.Modbus;

namespace Mes.Simulator.Tests;

public class ModbusFrameTests
{
    private static byte[] Pdu(byte[] adu) => adu[ModbusFrame.MbapLength..];

    [Fact]
    public void 읽기_요청은_MBAP_헤더와_빅엔디안_PDU로_인코딩된다()
    {
        var adu = ModbusFrame.ReadHoldingRequest(0x1234, 1, 100, 3);
        Assert.Equal(new byte[] { 0x12, 0x34, 0, 0, 0, 6, 1, 0x03, 0, 100, 0, 3 }, adu);
        var (tid, len, unit) = ModbusFrame.ParseHeader(adu);
        Assert.Equal((ushort)0x1234, tid);
        Assert.Equal(5, len);
        Assert.Equal(1, unit);
    }

    [Fact]
    public void 서버_처리_FC16_쓰기_후_FC03_읽기가_왕복된다()
    {
        var bank = new RegisterBank(64);
        var w = ModbusFrame.Handle(Pdu(ModbusFrame.WriteMultipleRequest(1, 1, 10, new ushort[] { 1, 65535, 300 })), bank);
        Assert.Equal(0x10, w[0]);
        var r = ModbusFrame.Handle(Pdu(ModbusFrame.ReadHoldingRequest(2, 1, 9, 5)), bank);
        Assert.Equal(new ushort[] { 0, 1, 65535, 300, 0 }, ModbusFrame.ParseReadResponse(r, 5));
    }

    [Fact]
    public void FC06_단일_쓰기는_요청을_그대로_에코한다()
    {
        var bank = new RegisterBank(16);
        var req = Pdu(ModbusFrame.WriteSingleRequest(1, 1, 3, 777));
        Assert.Equal(req, ModbusFrame.Handle(req, bank));
        Assert.Equal(777, bank.Get(3));
    }

    [Theory]
    [InlineData(60, 10, ModbusException.IllegalDataAddress)] // 범위 밖
    [InlineData(0, 126, ModbusException.IllegalDataValue)]   // 125개 초과
    [InlineData(0, 0, ModbusException.IllegalDataValue)]
    public void 잘못된_읽기는_예외_응답(int address, int count, ModbusException expected)
    {
        var resp = ModbusFrame.Handle(Pdu(ModbusFrame.ReadHoldingRequest(1, 1, (ushort)address, (ushort)count)), new RegisterBank(64));
        Assert.Equal(0x83, resp[0]);
        var ex = Assert.Throws<ModbusProtocolException>(() => ModbusFrame.ParseReadResponse(resp, count));
        Assert.Equal(expected, ex.Code);
    }

    [Fact]
    public void 지원하지_않는_함수코드는_IllegalFunction()
    {
        var resp = ModbusFrame.Handle(new byte[] { 0x05, 0, 1, 0xFF, 0 }, new RegisterBank(8));
        Assert.Equal(new byte[] { 0x85, (byte)ModbusException.IllegalFunction }, resp);
    }

    [Fact]
    public void 프로토콜_ID가_0이_아니면_거부()
    {
        var adu = ModbusFrame.ReadHoldingRequest(1, 1, 0, 1);
        adu[3] = 1;
        Assert.Throws<ModbusProtocolException>(() => ModbusFrame.ParseHeader(adu));
    }

    [Fact]
    public void 외부_쓰기만_Written_이벤트를_낸다()
    {
        var bank = new RegisterBank(8);
        var seen = new List<int>();
        bank.Written += (a, _) => seen.Add(a);
        bank.Set(1, 5);
        bank.SetRange(2, new ushort[] { 1, 2 });
        bank.Write(4, new ushort[] { 9 });
        Assert.Equal(new[] { 4 }, seen);
    }

    [Fact]
    public void 비트32_값은_상위_워드_먼저()
    {
        var bank = new RegisterBank(8);
        bank.Set32(2, 0x0001_0002);
        Assert.Equal(new ushort[] { 1, 2 }, bank.Read(2, 2));
        Assert.Equal(0x0001_0002u, bank.Get32(2));
    }

    [Fact]
    public void 이벤트_링버퍼_주소는_16개마다_순환한다()
    {
        Assert.Equal(RegisterMap.EventRingBase, RegisterMap.EventAddress(1));
        Assert.Equal(RegisterMap.EventRingBase + (15 * RegisterMap.EventStride), RegisterMap.EventAddress(16));
        Assert.Equal(RegisterMap.EventRingBase, RegisterMap.EventAddress(17));
        Assert.True(RegisterMap.EventAddress(16) + RegisterMap.EventStride <= RegisterMap.Size);
        Assert.True(RegisterMap.ResultAddress(32, 3) < RegisterMap.EventRingBase);
    }
}

public class ModbusTcpTests
{
    [Fact]
    public async Task TCP_클라이언트_서버_왕복_및_125개_초과_분할_읽기()
    {
        var bank = new RegisterBank(512);
        for (var i = 0; i < 300; i++) bank.Set(i, (ushort)(i * 3));
        await using var server = new ModbusTcpServer(bank, 0);
        server.Start();
        await using var client = new ModbusTcpClient("127.0.0.1", server.Port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(cts.Token);
        var values = await client.ReadHoldingAsync(0, 300, cts.Token);
        Assert.Equal(Enumerable.Range(0, 300).Select(i => (ushort)(i * 3)), values);

        await client.WriteAsync(400, new ushort[] { 7, 8, 9 }, cts.Token);
        await client.WriteAsync(410, new ushort[] { 42 }, cts.Token);
        Assert.Equal(new ushort[] { 7, 8, 9 }, bank.Read(400, 3));
        Assert.Equal(42, bank.Get(410));
    }

    [Fact]
    public async Task 서버_예외_응답은_클라이언트에서_ModbusProtocolException()
    {
        await using var server = new ModbusTcpServer(new RegisterBank(16), 0);
        server.Start();
        await using var client = new ModbusTcpClient("127.0.0.1", server.Port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(cts.Token);
        var ex = await Assert.ThrowsAsync<ModbusProtocolException>(() => client.ReadHoldingAsync(10, 10, cts.Token));
        Assert.Equal(ModbusException.IllegalDataAddress, ex.Code);
        Assert.True(client.IsConnected); // 프로토콜 오류는 연결을 끊지 않는다
    }

    [Fact]
    public async Task 서버가_연결을_끊으면_IOException_후_재연결_가능()
    {
        await using var server = new ModbusTcpServer(new RegisterBank(16), 0);
        server.Start();
        await using var client = new ModbusTcpClient("127.0.0.1", server.Port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(cts.Token);
        server.Paused = true;
        await Assert.ThrowsAsync<IOException>(() => client.ReadHoldingAsync(0, 1, cts.Token));
        Assert.False(client.IsConnected);
        server.Paused = false;
        await client.ConnectAsync(cts.Token);
        Assert.Single(await client.ReadHoldingAsync(0, 1, cts.Token));
    }
}
