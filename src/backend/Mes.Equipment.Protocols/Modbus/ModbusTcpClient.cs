using System.Net.Sockets;

namespace Mes.Equipment.Protocols.Modbus;

/// <summary>최소 Modbus TCP 클라이언트(요청-응답 직렬). 타임아웃은 호출자가 CancellationToken 으로.</summary>
public sealed class ModbusTcpClient : IAsyncDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly byte _unit;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private ushort _tid;

    public ModbusTcpClient(string host, int port, byte unit = 1)
    {
        _host = host;
        _port = port;
        _unit = unit;
    }

    public bool IsConnected => _tcp?.Connected == true;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await DisconnectAsync();
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(_host, _port, ct);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    public Task DisconnectAsync()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
        _stream = null;
        _tcp = null;
        return Task.CompletedTask;
    }

    public async Task<ushort[]> ReadHoldingAsync(int address, int count, CancellationToken ct)
    {
        var result = new ushort[count];
        for (var off = 0; off < count; off += ModbusFrame.MaxReadCount)
        {
            var n = Math.Min(ModbusFrame.MaxReadCount, count - off);
            var pdu = await Exchange(tid => ModbusFrame.ReadHoldingRequest(tid, _unit, (ushort)(address + off), (ushort)n), ct);
            ModbusFrame.ParseReadResponse(pdu, n).CopyTo(result, off);
        }
        return result;
    }

    public async Task WriteAsync(int address, IReadOnlyList<ushort> values, CancellationToken ct)
    {
        var pdu = values.Count == 1
            ? await Exchange(tid => ModbusFrame.WriteSingleRequest(tid, _unit, (ushort)address, values[0]), ct)
            : await Exchange(tid => ModbusFrame.WriteMultipleRequest(tid, _unit, (ushort)address, values), ct);
        ModbusFrame.ThrowIfException(pdu);
    }

    private async Task<byte[]> Exchange(Func<ushort, byte[]> build, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var stream = _stream ?? throw new IOException("연결되지 않았습니다.");
            var tid = unchecked(++_tid);
            await stream.WriteAsync(build(tid), ct);
            var header = new byte[ModbusFrame.MbapLength];
            if (!await ModbusTcpServer.ReadExact(stream, header, ct)) throw new IOException("연결이 끊겼습니다.");
            var (rtid, len, _) = ModbusFrame.ParseHeader(header);
            var pdu = new byte[len];
            if (!await ModbusTcpServer.ReadExact(stream, pdu, ct)) throw new IOException("연결이 끊겼습니다.");
            if (rtid != tid) throw new ModbusProtocolException($"트랜잭션 ID 불일치 {rtid} != {tid}");
            return pdu;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            await DisconnectAsync();
            throw new IOException("Modbus 통신 오류: " + ex.Message, ex);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _lock.Dispose();
    }
}
