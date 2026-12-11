using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

namespace Mes.Equipment.OpcUa;

/// <summary>가상 PLC 여러 대를 폴더별로 노출하는 OPC UA 서버(읽기 시점에 레지스터를 직접 읽어 항상 최신).</summary>
public sealed class PlcOpcUaServer : IAsyncDisposable
{
    private readonly ApplicationInstance _app;

    private PlcOpcUaServer(ApplicationInstance app, string url)
    {
        _app = app;
        Url = url;
    }

    public string Url { get; }

    public static async Task<PlcOpcUaServer> StartAsync(IReadOnlyDictionary<string, IRegisterBankReader> plcs, int port, string pkiRoot)
    {
        var app = await OpcUaApp.CreateAsync("MES Virtual PLC", ApplicationType.Server, pkiRoot, port);
        try
        {
            await app.Start(new Server(plcs));
        }
        catch (ServiceResultException ex)
        {
            throw new InvalidOperationException($"OPC UA 서버 시작 실패: {ex.Message} / {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message} / {ex.InnerResult}", ex);
        }
        return new PlcOpcUaServer(app, $"opc.tcp://localhost:{port}/mes");
    }

    public ValueTask DisposeAsync()
    {
        _app.Stop();
        return ValueTask.CompletedTask;
    }

    private sealed class Server : StandardServer
    {
        private readonly IReadOnlyDictionary<string, IRegisterBankReader> _plcs;

        public Server(IReadOnlyDictionary<string, IRegisterBankReader> plcs) => _plcs = plcs;

        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration) =>
            new(server, configuration, null, new PlcNodeManager(server, configuration, _plcs));

        protected override ServerProperties LoadServerProperties() => new()
        {
            ManufacturerName = "MES Battery Formation (personal project / virtual factory)",
            ProductName = "Virtual PLC",
            ProductUri = "urn:mes-battery:virtual-plc",
            SoftwareVersion = "1.0",
            BuildNumber = "1",
            BuildDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        };
    }

    private sealed class PlcNodeManager : CustomNodeManager2
    {
        private readonly IReadOnlyDictionary<string, IRegisterBankReader> _plcs;

        public PlcNodeManager(IServerInternal server, ApplicationConfiguration configuration, IReadOnlyDictionary<string, IRegisterBankReader> plcs)
            : base(server, configuration, PlcNodeLayout.NamespaceUri)
        {
            _plcs = plcs;
        }

        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            lock (Lock)
            {
                if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out var refs))
                    externalReferences[ObjectIds.ObjectsFolder] = refs = new List<IReference>();
                foreach (var (id, bank) in _plcs)
                {
                    var folder = new FolderState(null)
                    {
                        SymbolicName = id,
                        ReferenceTypeId = ReferenceTypes.Organizes,
                        TypeDefinitionId = ObjectTypeIds.FolderType,
                        NodeId = new NodeId(id, NamespaceIndex),
                        BrowseName = new QualifiedName(id, NamespaceIndex),
                        DisplayName = new LocalizedText(id),
                        EventNotifier = EventNotifiers.None,
                    };
                    folder.AddReference(ReferenceTypes.Organizes, true, ObjectIds.ObjectsFolder);
                    refs.Add(new NodeStateReference(ReferenceTypes.Organizes, false, folder.NodeId));

                    foreach (var tag in PlcNodeLayout.Scalars)
                    {
                        var t = tag;
                        var v = Variable(folder, id, t.Name, DataTypeIds.Double, ValueRanks.Scalar, 0.0, t.Writable);
                        v.OnSimpleReadValue = (ISystemContext _, NodeState _, ref object value) =>
                        {
                            value = PlcNodeLayout.ReadScalar(bank, t);
                            return ServiceResult.Good;
                        };
                        if (t.Writable)
                        {
                            v.OnSimpleWriteValue = (ISystemContext _, NodeState _, ref object value) =>
                            {
                                bank.Write(t.Address, PlcNodeLayout.Encode(t, Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)));
                                return ServiceResult.Good;
                            };
                        }
                    }

                    var ring = Variable(folder, id, PlcNodeLayout.EventRing, DataTypeIds.Int32, ValueRanks.OneDimension, Array.Empty<int>(), false);
                    ring.OnSimpleReadValue = (ISystemContext _, NodeState _, ref object value) =>
                    {
                        value = bank.Read(Protocols.RegisterMap.EventRingBase, Protocols.RegisterMap.EventRingSize * Protocols.RegisterMap.EventStride).Select(x => (int)x).ToArray();
                        return ServiceResult.Good;
                    };
                    var results = Variable(folder, id, PlcNodeLayout.Results, DataTypeIds.Double, ValueRanks.OneDimension, Array.Empty<double>(), false);
                    results.OnSimpleReadValue = (ISystemContext _, NodeState _, ref object value) =>
                    {
                        var raw = bank.Read(Protocols.RegisterMap.ResultBase, Protocols.RegisterMap.ResultSlots * Protocols.RegisterMap.ResultStride);
                        var arr = new double[raw.Length];
                        for (var i = 0; i < raw.Length; i++) arr[i] = raw[i] / PlcNodeLayout.ResultFields[i % Protocols.RegisterMap.ResultStride].Scale;
                        value = arr;
                        return ServiceResult.Good;
                    };
                    AddPredefinedNode(SystemContext, folder);
                }
            }
        }

        private BaseDataVariableState Variable(FolderState parent, string eq, string name, NodeId dataType, int valueRank, object initial, bool writable)
        {
            var v = new BaseDataVariableState(parent)
            {
                SymbolicName = name,
                ReferenceTypeId = ReferenceTypes.Organizes,
                TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
                NodeId = new NodeId(PlcNodeLayout.NodeName(eq, name), NamespaceIndex),
                BrowseName = new QualifiedName(name, NamespaceIndex),
                DisplayName = new LocalizedText(name),
                DataType = dataType,
                ValueRank = valueRank,
                AccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                UserAccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
                Historizing = false,
                Value = initial,
                StatusCode = StatusCodes.Good,
                Timestamp = DateTime.UtcNow,
            };
            parent.AddChild(v);
            return v;
        }
    }
}
