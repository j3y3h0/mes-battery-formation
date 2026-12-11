using Opc.Ua;
using Opc.Ua.Client;

namespace Mes.Equipment.OpcUa;

/// <summary>수집기용 얇은 OPC UA 클라이언트: 이름으로 여러 노드를 한 번의 Read 로 읽고, 값을 쓴다.</summary>
public sealed class OpcUaTagClient : IAsyncDisposable
{
    private readonly string _url;
    private readonly string _pkiRoot;
    private ApplicationConfiguration? _config;
    private ISession? _session;
    private ushort _ns;

    public OpcUaTagClient(string url, string pkiRoot)
    {
        _url = url;
        _pkiRoot = pkiRoot;
    }

    public bool IsConnected => _session?.Connected == true;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await DisconnectAsync();
        _config ??= (await OpcUaApp.CreateAsync("MES Collector", ApplicationType.Client, _pkiRoot)).ApplicationConfiguration;
        var desc = CoreClientUtils.SelectEndpoint(_config, _url, false, 5000);
        var endpoint = new ConfiguredEndpoint(null, desc, EndpointConfiguration.Create(_config));
        _session = await Session.Create(_config, endpoint, false, "mes-collector", 60000, new UserIdentity(new AnonymousIdentityToken()), null, ct);
        var idx = _session.NamespaceUris.GetIndex(PlcNodeLayout.NamespaceUri);
        if (idx < 0) throw new IOException($"서버에 네임스페이스 {PlcNodeLayout.NamespaceUri} 가 없습니다.");
        _ns = (ushort)idx;
    }

    public async Task DisconnectAsync()
    {
        if (_session is not null)
        {
            try
            {
                await _session.CloseAsync();
            }
            catch (ServiceResultException)
            {
            }
            _session.Dispose();
            _session = null;
        }
    }

    public async Task<object?[]> ReadAsync(IReadOnlyList<string> nodeNames, CancellationToken ct)
    {
        var session = _session ?? throw new IOException("OPC UA 세션이 없습니다.");
        var ids = new ReadValueIdCollection(nodeNames.Select(n => new ReadValueId { NodeId = new NodeId(n, _ns), AttributeId = Attributes.Value }));
        try
        {
            var resp = await session.ReadAsync(null, 0, TimestampsToReturn.Neither, ids, ct);
            var result = new object?[nodeNames.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var dv = resp.Results[i];
                if (StatusCode.IsBad(dv.StatusCode)) throw new IOException($"{nodeNames[i]} 읽기 실패: {dv.StatusCode}");
                result[i] = dv.Value;
            }
            return result;
        }
        catch (ServiceResultException ex)
        {
            await DisconnectAsync();
            throw new IOException("OPC UA 통신 오류: " + ex.Message, ex);
        }
    }

    public async Task WriteAsync(string nodeName, double value, CancellationToken ct)
    {
        var session = _session ?? throw new IOException("OPC UA 세션이 없습니다.");
        var wv = new WriteValueCollection
        {
            new WriteValue { NodeId = new NodeId(nodeName, _ns), AttributeId = Attributes.Value, Value = new DataValue(new Variant(value)) },
        };
        try
        {
            var resp = await session.WriteAsync(null, wv, ct);
            if (StatusCode.IsBad(resp.Results[0])) throw new IOException($"{nodeName} 쓰기 실패: {resp.Results[0]}");
        }
        catch (ServiceResultException ex)
        {
            await DisconnectAsync();
            throw new IOException("OPC UA 통신 오류: " + ex.Message, ex);
        }
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}
