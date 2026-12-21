using Hmi.Hw.Device.Modbus;
using Hmi.Tests.Fakes;
using Xunit;

namespace Hmi.Tests;

// 가짜 슬레이브 자체 점검 (마스터 없이 framer로 요청 → 응답)
public class FakeModbusSlaveTests
{
    static async Task<byte[]> Exchange(FakeModbusSlave s, IModbusFramer framer, byte[] pdu)
    {
        var got = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<byte[]> h = b => got.TrySetResult(b);
        s.BytesReceived += h;
        try
        {
            s.Write(framer.Encode(pdu));
            var frame = await got.Task.WaitAsync(TimeSpan.FromSeconds(2));
            return framer.Push(frame, ModbusPdu.ResponseLength(pdu)) ?? throw new Exception("framer가 응답을 버림");
        }
        finally
        {
            s.BytesReceived -= h;
        }
    }

    [Fact]
    public async Task Tcp_ReadInput_ReturnsDefault()
    {
        await using var s = new FakeModbusSlave(tcp: true);
        await s.OpenAsync(default);
        var r = await Exchange(s, new ModbusTcpFramer(1), ModbusPdu.Read(ModbusPdu.ReadInputRegisters, 10, 1));
        Assert.Equal(new ushort[] { 5000 }, ModbusPdu.ParseRegisters(r, 1));
    }

    [Fact]
    public async Task RequestCount_CountsEveryWrite_IncludingNoResponse()
    {
        await using var s = new FakeModbusSlave(tcp: true);
        await s.OpenAsync(default);
        var framer = new ModbusTcpFramer(1);
        await Exchange(s, framer, ModbusPdu.Read(ModbusPdu.ReadInputRegisters, 10, 1));
        Assert.Equal(1, s.RequestCount);
        s.Fault = new FakeFault(FakeFaultKind.NoResponse);
        s.Write(framer.Encode(ModbusPdu.Read(ModbusPdu.ReadInputRegisters, 10, 1)));
        Assert.Equal(2, s.RequestCount);
    }

    [Fact]
    public async Task Rtu_ReadOnlyWrite_Ex02_ExceptionFault_NotApplied()
    {
        await using var s = new FakeModbusSlave(tcp: false);
        await s.OpenAsync(default);
        var framer = new ModbusRtuFramer(3, 19200);
        Assert.Equal(new byte[] { 0x86, 2 }, await Exchange(s, framer, ModbusPdu.WriteRegister(10, 1)));

        s.Fault = new FakeFault(FakeFaultKind.ModbusException, 6);
        Assert.Equal(new byte[] { 0x86, 6 }, await Exchange(s, framer, ModbusPdu.WriteRegister(1, 0x1234)));
        Assert.Equal(new ushort[] { 0 }, s.Get(ModbusArea.Holding, 1));
    }

    [Fact]
    public async Task Delay_OverlappingRequests_ArriveInOrder()
    {
        await using var s = new FakeModbusSlave(tcp: false);
        await s.OpenAsync(default);
        var framer = new ModbusRtuFramer(3, 19200);
        var order = new List<byte>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.BytesReceived += b =>
        {
            lock (order)
            {
                order.Add(b[3]); // 주소 에코 하위 바이트
                if (order.Count == 2)
                    done.TrySetResult();
            }
        };
        s.Fault = new FakeFault(FakeFaultKind.Delay, 100);
        s.Write(framer.Encode(ModbusPdu.WriteRegister(0, 1)));
        s.Fault = new FakeFault(FakeFaultKind.Delay, 0);
        s.Write(framer.Encode(ModbusPdu.WriteRegister(1, 1)));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new byte[] { 0, 1 }, order);
    }
}
