using System.Net;
using System.Net.Sockets;

namespace Mes.Equipment.Protocols.Modbus;

/// <summary>최소 Modbus TCP 서버(FC03/06/16). 연결마다 비동기 루프.</summary>
public sealed class ModbusTcpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly IRegisterBank _bank;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _clients = new();
    private Task? _acceptLoop;

    public ModbusTcpServer(IRegisterBank bank, int port, IPAddress? address = null)
    {
        _bank = bank;
        _listener = new TcpListener(address ?? IPAddress.Loopback, port);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>테스트용: 연결을 받지 않는 상태(설비 전원 OFF/네트워크 단절 흉내).</summary>
    public bool Paused { get; set; }

    public int ConnectedClients;

    public void Start()
    {
        _listener.Start();
        _acceptLoop = AcceptLoop(_cts.Token);
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            lock (_clients) _clients.Add(Serve(client, ct));
        }
    }

    private async Task Serve(TcpClient client, CancellationToken ct)
    {
        Interlocked.Increment(ref ConnectedClients);
        try
        {
            using var _ = client;
            client.NoDelay = true;
            var stream = client.GetStream();
            var header = new byte[ModbusFrame.MbapLength];
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExact(stream, header, ct)) break;
                if (Paused) break; // 단절 흉내: 연결을 끊는다
                var (tid, pduLen, unit) = ModbusFrame.ParseHeader(header);
                var pdu = new byte[pduLen];
                if (!await ReadExact(stream, pdu, ct)) break;
                var resp = ModbusFrame.Handle(pdu, _bank);
                await stream.WriteAsync(ModbusFrame.Wrap(tid, unit, resp), ct);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (IOException) { }
        catch (ModbusProtocolException) { }
        catch (SocketException) { }
        finally
        {
            Interlocked.Decrement(ref ConnectedClients);
        }
    }

    internal static async Task<bool> ReadExact(Stream s, byte[] buf, CancellationToken ct)
    {
        var read = 0;
        while (read < buf.Length)
        {
            var n = await s.ReadAsync(buf.AsMemory(read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener.Stop();
        if (_acceptLoop is not null) await _acceptLoop.ConfigureAwait(false);
        Task[] clients;
        lock (_clients) clients = _clients.ToArray();
        await Task.WhenAll(clients).ConfigureAwait(false);
        _cts.Dispose();
    }
}
