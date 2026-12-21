using Hmi.Hw.Device.Modbus;
using Xunit;

namespace Hmi.Tests;

public class ModbusPduTests
{
    [Fact]
    public void Crc_MatchesModbusExample()
    {
        ushort crc = ModbusCrc.Compute([0x01, 0x03, 0x00, 0x00, 0x00, 0x01]);
        Assert.Equal(0x84, (byte)crc);        // 하위 먼저
        Assert.Equal(0x0A, (byte)(crc >> 8));
    }

    [Fact]
    public void Read_BuildsBigEndianAddressAndCount()
    {
        Assert.Equal(new byte[] { 0x03, 0x01, 0x02, 0x00, 0x0A }, ModbusPdu.Read(ModbusPdu.ReadHoldingRegisters, 0x0102, 10));
    }

    [Fact]
    public void WriteCoil_OnIsFF00()
    {
        Assert.Equal(new byte[] { 0x05, 0x00, 0x07, 0xFF, 0x00 }, ModbusPdu.WriteCoil(7, true));
        Assert.Equal(new byte[] { 0x05, 0x00, 0x07, 0x00, 0x00 }, ModbusPdu.WriteCoil(7, false));
    }

    [Fact]
    public void WriteCoils_PacksLsbFirst()
    {
        bool[] v = [true, false, true, true, false, false, false, false, true];
        Assert.Equal(new byte[] { 0x0F, 0x00, 0x00, 0x00, 0x09, 0x02, 0x0D, 0x01 }, ModbusPdu.WriteCoils(0, v));
    }

    [Fact]
    public void WriteRegisters_ByteCountAndValues()
    {
        Assert.Equal(new byte[] { 0x10, 0x00, 0x02, 0x00, 0x02, 0x04, 0x12, 0x34, 0xAB, 0xCD }, ModbusPdu.WriteRegisters(2, [0x1234, 0xABCD]));
    }

    [Theory]
    [InlineData(ModbusPdu.ReadCoils, 9, 4)]        // 2 + 2바이트
    [InlineData(ModbusPdu.ReadHoldingRegisters, 3, 8)]
    [InlineData(ModbusPdu.WriteSingleRegister, 0, 5)]
    public void ResponseLength_ByFunction(byte fc, int count, int expected)
    {
        var req = fc == ModbusPdu.WriteSingleRegister ? ModbusPdu.WriteRegister(0, 1) : ModbusPdu.Read(fc, 0, (ushort)count);
        Assert.Equal(expected, ModbusPdu.ResponseLength(req));
    }

    [Fact]
    public void Matches_ChecksFunctionByteCountAndEcho()
    {
        var read = ModbusPdu.Read(ModbusPdu.ReadHoldingRegisters, 0, 1);
        Assert.True(ModbusPdu.Matches(read, [0x03, 0x02, 0x00, 0x05]));
        Assert.False(ModbusPdu.Matches(read, [0x04, 0x02, 0x00, 0x05]));   // 다른 FC
        Assert.True(ModbusPdu.Matches(read, [0x83, 0x02]));               // 예외 응답
        Assert.False(ModbusPdu.Matches(read, [0x84, 0x02]));

        var write = ModbusPdu.WriteRegister(1, 7);
        Assert.True(ModbusPdu.Matches(write, write));
        Assert.False(ModbusPdu.Matches(write, ModbusPdu.WriteRegister(1, 8)));
    }

    [Fact]
    public void ParseBitsAndRegisters()
    {
        Assert.Equal(new[] { true, false, true }, ModbusPdu.ParseBits([0x01, 0x01, 0x05], 3));
        Assert.Equal(new ushort[] { 0x1234, 0x0001 }, ModbusPdu.ParseRegisters([0x03, 0x04, 0x12, 0x34, 0x00, 0x01], 2));
    }

    [Fact]
    public void ExceptionText_KnownCodes()
    {
        Assert.Equal("Illegal Data Address", ModbusPdu.ExceptionText(2));
        Assert.Equal("Gateway Target Failed to Respond", ModbusPdu.ExceptionText(0x0B));
    }
}
