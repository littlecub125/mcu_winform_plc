using Hmi.Hw.Device.Modbus;
using Xunit;

namespace Hmi.Tests;

public class ModbusFramerTests
{
    static readonly byte[] ReadReq = ModbusPdu.Read(ModbusPdu.ReadHoldingRegisters, 0, 1);
    static readonly byte[] ReadResp = [0x03, 0x02, 0x00, 0x2A];

    static byte[] Rtu(byte slave, byte[] pdu)
    {
        var f = new byte[pdu.Length + 3];
        f[0] = slave;
        pdu.CopyTo(f, 1);
        ushort crc = ModbusCrc.Compute(f.AsSpan(0, pdu.Length + 1));
        f[^2] = (byte)crc;
        f[^1] = (byte)(crc >> 8);
        return f;
    }

    static byte[] Mbap(ushort tid, byte unit, byte[] pdu) =>
        [(byte)(tid >> 8), (byte)tid, 0, 0, 0, (byte)(pdu.Length + 1), unit, .. pdu];

    [Fact]
    public void Rtu_Encode_MatchesExample()
    {
        Assert.Equal(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x01, 0x84, 0x0A }, new ModbusRtuFramer(1, 9600).Encode(ReadReq));
    }

    [Fact]
    public void Rtu_InterFrameGap_ByBaud()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(5), new ModbusRtuFramer(1, 9600).InterFrameGap);   // 4.01ms 올림
        Assert.Equal(TimeSpan.FromMilliseconds(2), new ModbusRtuFramer(1, 115200).InterFrameGap); // 1.75ms 올림
    }

    [Fact]
    public void Rtu_Push_ByteByByte_UsesExpectedLength()
    {
        var f = new ModbusRtuFramer(1, 9600);
        f.Encode(ReadReq);
        var frame = Rtu(1, ReadResp);
        byte[]? pdu = null;
        foreach (var b in frame)
            pdu ??= f.Push([b], ModbusPdu.ResponseLength(ReadReq));
        Assert.Equal(ReadResp, pdu);
    }

    [Fact]
    public void Rtu_Push_ExceptionFrameIsFiveBytes()
    {
        var f = new ModbusRtuFramer(1, 9600);
        f.Encode(ReadReq);
        Assert.Equal(new byte[] { 0x83, 0x02 }, f.Push(Rtu(1, [0x83, 0x02]), ModbusPdu.ResponseLength(ReadReq)));
    }

    [Fact]
    public void Rtu_Push_SkipsLeadingGarbage_BadCrcCounted()
    {
        var f = new ModbusRtuFramer(1, 9600);
        f.Encode(ReadReq);
        Assert.Equal(ReadResp, f.Push([0x00, 0x55, .. Rtu(1, ReadResp)], 4));
        Assert.Equal(1, f.MismatchCount);

        var bad = Rtu(1, ReadResp);
        bad[^1] ^= 0xFF;
        Assert.Null(f.Push(bad, 4));
        Assert.Equal(2, f.MismatchCount);
    }

    [Fact]
    public void Rtu_Push_NoiseLookingLikeAddress_Resyncs()
    {
        var f = new ModbusRtuFramer(1, 9600);
        f.Encode(ReadReq);
        // 잡음 0x01이 주소처럼 보여 잘못된 시작점 → CRC 실패 → 한 바이트 밀어 진짜 응답 찾음
        Assert.Equal(ReadResp, f.Push([0x01, .. Rtu(1, ReadResp)], 4));
    }

    [Fact]
    public void Tcp_Encode_ClearsLeftoverFragment()
    {
        var f = new ModbusTcpFramer(1);
        f.Encode(ReadReq);
        Assert.Null(f.Push(Mbap(1, 1, ReadResp)[..4], 4)); // 늦은 응답 조각
        f.Encode(ReadReq); // tid 2
        Assert.Equal(ReadResp, f.Push(Mbap(2, 1, ReadResp), 4));
    }

    [Fact]
    public void Tcp_Encode_IncrementsTransaction()
    {
        var f = new ModbusTcpFramer(7);
        Assert.Equal(Mbap(1, 7, ReadReq), f.Encode(ReadReq));
        Assert.Equal(Mbap(2, 7, ReadReq), f.Encode(ReadReq));
    }

    [Fact]
    public void Tcp_Push_DropsOtherTransactionAndUnit_ThenAcceptsMatch()
    {
        var f = new ModbusTcpFramer(7);
        f.Encode(ReadReq); // tid 1
        Assert.Equal(ReadResp, f.Push([.. Mbap(9, 7, ReadResp), .. Mbap(1, 8, ReadResp), .. Mbap(1, 7, ReadResp)], 4));
        Assert.Equal(2, f.MismatchCount);
    }

    [Fact]
    public void Tcp_Push_Fragmented()
    {
        var f = new ModbusTcpFramer(1);
        f.Encode(ReadReq);
        var frame = Mbap(1, 1, ReadResp);
        Assert.Null(f.Push(frame[..5], 4));
        Assert.Equal(ReadResp, f.Push(frame[5..], 4));
    }

    [Fact]
    public void Tcp_Push_BadLength_ClearsAndCounts()
    {
        var f = new ModbusTcpFramer(1);
        f.Encode(ReadReq);
        Assert.Null(f.Push([0, 1, 0, 0, 0x01, 0x00, 1, 3], 4)); // 길이 256
        Assert.Equal(1, f.MismatchCount);
    }
}
