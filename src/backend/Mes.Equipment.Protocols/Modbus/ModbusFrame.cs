using System.Buffers.Binary;

namespace Mes.Equipment.Protocols.Modbus;

public enum ModbusFunction : byte
{
    ReadHoldingRegisters = 0x03,
    WriteSingleRegister = 0x06,
    WriteMultipleRegisters = 0x10,
}

public enum ModbusException : byte
{
    IllegalFunction = 0x01,
    IllegalDataAddress = 0x02,
    IllegalDataValue = 0x03,
    ServerDeviceFailure = 0x04,
}

public sealed class ModbusProtocolException : Exception
{
    public ModbusProtocolException(string message) : base(message) { }
    public ModbusProtocolException(ModbusException code) : base($"Modbus exception {code}") => Code = code;
    public ModbusException? Code { get; }
}

/// <summary>
/// Modbus TCP ADU 인코딩/디코딩(MBAP 헤더 7바이트 + PDU). 순수 함수 — 소켓과 분리해 단위 테스트.
/// MBAP: TransactionId(2) ProtocolId(2)=0 Length(2)=UnitId+PDU 길이 UnitId(1)
/// </summary>
public static class ModbusFrame
{
    public const int MbapLength = 7;
    public const int MaxReadCount = 125;
    public const int MaxWriteCount = 123;

    public static byte[] ReadHoldingRequest(ushort tid, byte unit, ushort address, ushort count)
    {
        var pdu = new byte[5];
        pdu[0] = (byte)ModbusFunction.ReadHoldingRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), count);
        return Wrap(tid, unit, pdu);
    }

    public static byte[] WriteSingleRequest(ushort tid, byte unit, ushort address, ushort value)
    {
        var pdu = new byte[5];
        pdu[0] = (byte)ModbusFunction.WriteSingleRegister;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), value);
        return Wrap(tid, unit, pdu);
    }

    public static byte[] WriteMultipleRequest(ushort tid, byte unit, ushort address, IReadOnlyList<ushort> values)
    {
        var pdu = new byte[6 + (values.Count * 2)];
        pdu[0] = (byte)ModbusFunction.WriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), (ushort)values.Count);
        pdu[5] = (byte)(values.Count * 2);
        for (var i = 0; i < values.Count; i++)
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6 + (i * 2)), values[i]);
        return Wrap(tid, unit, pdu);
    }

    public static byte[] Wrap(ushort tid, byte unit, ReadOnlySpan<byte> pdu)
    {
        var adu = new byte[MbapLength + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(adu.AsSpan(0), tid);
        BinaryPrimitives.WriteUInt16BigEndian(adu.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(adu.AsSpan(4), (ushort)(pdu.Length + 1));
        adu[6] = unit;
        pdu.CopyTo(adu.AsSpan(MbapLength));
        return adu;
    }

    /// <summary>MBAP 헤더에서 (트랜잭션 ID, 남은 바이트 수 = PDU 길이).</summary>
    public static (ushort Tid, int PduLength, byte Unit) ParseHeader(ReadOnlySpan<byte> mbap)
    {
        if (mbap.Length < MbapLength) throw new ModbusProtocolException("MBAP 헤더가 짧습니다.");
        var protocol = BinaryPrimitives.ReadUInt16BigEndian(mbap[2..]);
        if (protocol != 0) throw new ModbusProtocolException($"알 수 없는 프로토콜 ID {protocol}");
        var len = BinaryPrimitives.ReadUInt16BigEndian(mbap[4..]);
        if (len is < 2 or > 254) throw new ModbusProtocolException($"잘못된 길이 {len}");
        return (BinaryPrimitives.ReadUInt16BigEndian(mbap), len - 1, mbap[6]);
    }

    public static ushort[] ParseReadResponse(ReadOnlySpan<byte> pdu, int expectedCount)
    {
        ThrowIfException(pdu);
        if (pdu[0] != (byte)ModbusFunction.ReadHoldingRegisters) throw new ModbusProtocolException("응답 함수 코드 불일치");
        var bytes = pdu[1];
        if (bytes != expectedCount * 2 || pdu.Length < 2 + bytes) throw new ModbusProtocolException("응답 길이 불일치");
        var result = new ushort[expectedCount];
        for (var i = 0; i < expectedCount; i++)
            result[i] = BinaryPrimitives.ReadUInt16BigEndian(pdu[(2 + (i * 2))..]);
        return result;
    }

    public static void ThrowIfException(ReadOnlySpan<byte> pdu)
    {
        if (pdu.Length == 0) throw new ModbusProtocolException("빈 PDU");
        if ((pdu[0] & 0x80) != 0) throw new ModbusProtocolException((ModbusException)(pdu.Length > 1 ? pdu[1] : 4));
    }

    /// <summary>서버 측: 요청 PDU 를 레지스터 뱅크에 적용하고 응답 PDU 를 만든다.</summary>
    public static byte[] Handle(ReadOnlySpan<byte> pdu, IRegisterBank bank)
    {
        if (pdu.Length == 0) return Error(0, ModbusException.IllegalFunction);
        var fc = pdu[0];
        try
        {
            switch ((ModbusFunction)fc)
            {
                case ModbusFunction.ReadHoldingRegisters:
                {
                    if (pdu.Length < 5) return Error(fc, ModbusException.IllegalDataValue);
                    var addr = BinaryPrimitives.ReadUInt16BigEndian(pdu[1..]);
                    var count = BinaryPrimitives.ReadUInt16BigEndian(pdu[3..]);
                    if (count is 0 or > MaxReadCount) return Error(fc, ModbusException.IllegalDataValue);
                    if (addr + count > bank.Size) return Error(fc, ModbusException.IllegalDataAddress);
                    var values = bank.Read(addr, count);
                    var resp = new byte[2 + (count * 2)];
                    resp[0] = fc;
                    resp[1] = (byte)(count * 2);
                    for (var i = 0; i < count; i++)
                        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(2 + (i * 2)), values[i]);
                    return resp;
                }
                case ModbusFunction.WriteSingleRegister:
                {
                    if (pdu.Length < 5) return Error(fc, ModbusException.IllegalDataValue);
                    var addr = BinaryPrimitives.ReadUInt16BigEndian(pdu[1..]);
                    if (addr >= bank.Size) return Error(fc, ModbusException.IllegalDataAddress);
                    bank.Write(addr, new[] { BinaryPrimitives.ReadUInt16BigEndian(pdu[3..]) });
                    return pdu[..5].ToArray();
                }
                case ModbusFunction.WriteMultipleRegisters:
                {
                    if (pdu.Length < 6) return Error(fc, ModbusException.IllegalDataValue);
                    var addr = BinaryPrimitives.ReadUInt16BigEndian(pdu[1..]);
                    var count = BinaryPrimitives.ReadUInt16BigEndian(pdu[3..]);
                    if (count is 0 or > MaxWriteCount || pdu[5] != count * 2 || pdu.Length < 6 + (count * 2))
                        return Error(fc, ModbusException.IllegalDataValue);
                    if (addr + count > bank.Size) return Error(fc, ModbusException.IllegalDataAddress);
                    var values = new ushort[count];
                    for (var i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadUInt16BigEndian(pdu[(6 + (i * 2))..]);
                    bank.Write(addr, values);
                    return pdu[..5].ToArray();
                }
                default:
                    return Error(fc, ModbusException.IllegalFunction);
            }
        }
        catch (Exception)
        {
            return Error(fc, ModbusException.ServerDeviceFailure);
        }
    }

    private static byte[] Error(byte fc, ModbusException e) => new[] { (byte)(fc | 0x80), (byte)e };
}

/// <summary>레지스터 저장소(스레드 안전 구현 필요).</summary>
public interface IRegisterBank
{
    int Size { get; }
    ushort[] Read(int address, int count);
    void Write(int address, IReadOnlyList<ushort> values);
}

public sealed class RegisterBank : IRegisterBank
{
    private readonly ushort[] _regs;
    private readonly object _gate = new();

    public RegisterBank(int size = RegisterMap.Size) => _regs = new ushort[size];

    public int Size => _regs.Length;

    /// <summary>외부(수집기) 쓰기 알림 — 시뮬레이터가 START_PERMIT 등을 감지.</summary>
    public event Action<int, IReadOnlyList<ushort>>? Written;

    public ushort[] Read(int address, int count)
    {
        lock (_gate) return _regs.AsSpan(address, count).ToArray();
    }

    public void Write(int address, IReadOnlyList<ushort> values)
    {
        lock (_gate)
            for (var i = 0; i < values.Count; i++) _regs[address + i] = values[i];
        Written?.Invoke(address, values);
    }

    /// <summary>설비 내부 쓰기(Written 이벤트 없음).</summary>
    public void Set(int address, ushort value)
    {
        lock (_gate) _regs[address] = value;
    }

    public void SetRange(int address, IReadOnlyList<ushort> values)
    {
        lock (_gate)
            for (var i = 0; i < values.Count; i++) _regs[address + i] = values[i];
    }

    public void Set32(int address, uint value)
    {
        var (hi, lo) = RegisterMap.Split(value);
        lock (_gate)
        {
            _regs[address] = hi;
            _regs[address + 1] = lo;
        }
    }

    public ushort Get(int address)
    {
        lock (_gate) return _regs[address];
    }

    public uint Get32(int address)
    {
        lock (_gate) return RegisterMap.Join(_regs[address], _regs[address + 1]);
    }
}
