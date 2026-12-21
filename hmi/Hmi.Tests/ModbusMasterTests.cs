using Hmi.Hw.Device;
using Hmi.Hw.Device.Modbus;
using Hmi.Tests.Fakes;
using Xunit;

namespace Hmi.Tests;

// 원본 SkeletonWinform.Tests/ModbusMasterTests 이식. SimTransport+SimModbusDevice → FakeModbusSlave로 TCP·RTU 각각 실제 프레임 왕복
// 바꾼 것은 셋업뿐 (Rig 생성자, SimFault→FakeFault, Sim.SetRaw/GetRaw→Set/Get). 이름·타이밍·단언은 원본 그대로
public class ModbusMasterTests
{
    static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    sealed class Rig : IAsyncDisposable
    {
        public FakeModbusSlave Sim { get; }
        public FakeModbusSlave Transport => Sim;
        public ModbusMaster Master { get; }

        public Rig(bool tcp, int retries = 2, TimeSpan? timeout = null)
        {
            Sim = new FakeModbusSlave(tcp);
            Sim.OpenAsync(CancellationToken.None).Wait();
            IModbusFramer framer = tcp ? new ModbusTcpFramer(1) : new ModbusRtuFramer(3, 19200);
            Master = new ModbusMaster(Sim, framer, "인버터1", timeout ?? Timeout, retries);
        }

        public ValueTask DisposeAsync()
        {
            Master.Dispose();
            return Transport.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadInputRegisters_ReturnsDefault(bool tcp)
    {
        await using var r = new Rig(tcp);
        Assert.Equal(new ushort[] { 5000 }, await r.Master.ReadRegistersAsync(ModbusArea.Input, 10, 1, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteRegisters_ThenReadHolding(bool tcp)
    {
        await using var r = new Rig(tcp);
        await r.Master.WriteRegisterAsync(1, 1234, CancellationToken.None);
        await r.Master.WriteRegistersAsync(2, [0x0001, 0x0002], CancellationToken.None);
        Assert.Equal(new ushort[] { 0, 1234, 1, 2 }, await r.Master.ReadRegistersAsync(ModbusArea.Holding, 0, 4, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteCoils_ThenReadBits(bool tcp)
    {
        await using var r = new Rig(tcp);
        await r.Master.WriteCoilAsync(5, true, CancellationToken.None);
        await r.Master.WriteCoilsAsync(0, [true], CancellationToken.None);
        Assert.Equal(new ushort[] { 1 }, r.Sim.Get(ModbusArea.Coil, 0)); // Reset
        Assert.Equal(new[] { true }, await r.Master.ReadBitsAsync(ModbusArea.Coil, 5, 1, CancellationToken.None));
        Assert.Equal(new[] { false }, await r.Master.ReadBitsAsync(ModbusArea.Discrete, 0, 1, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UndefinedAddress_IllegalDataAddress_NotRetried(bool tcp)
    {
        await using var r = new Rig(tcp);
        var e = await Assert.ThrowsAsync<DeviceException>(() => r.Master.ReadRegistersAsync(ModbusArea.Holding, 100, 1, CancellationToken.None));
        Assert.Equal(DeviceErrorKind.DeviceError, e.Kind);
        Assert.Equal(2, e.Code);
        Assert.Equal("Illegal Data Address", e.Message);
        Assert.Equal(1, r.Sim.RequestCount); // E27: 예외 응답은 재시도 안 함
    }

    [Fact]
    public async Task WriteReadOnlyRegister_Rejected()
    {
        await using var r = new Rig(true);
        var e = await Assert.ThrowsAsync<DeviceException>(() => r.Master.WriteRegisterAsync(10, 1, CancellationToken.None)); // input 영역 주소 → holding 10 없음
        Assert.Equal(2, e.Code);
        Assert.Equal(1, r.Sim.RequestCount); // E27
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExceptionFault_ReturnsCode(bool tcp)
    {
        await using var r = new Rig(tcp);
        r.Sim.Fault = new FakeFault(FakeFaultKind.ModbusException, 6);
        var e = await Assert.ThrowsAsync<DeviceException>(() => r.Master.ReadRegistersAsync(ModbusArea.Input, 10, 1, CancellationToken.None));
        Assert.Equal(6, e.Code);
        Assert.Equal("Slave Device Busy", e.Message);
        Assert.Equal(1, r.Sim.RequestCount); // E27
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExceptionFault_WriteNotApplied(bool tcp)
    {
        // 장치가 예외(바쁨)로 답하면 쓰기는 적용 안 됨 (실제 장치처럼)
        await using var r = new Rig(tcp);
        r.Sim.Fault = new FakeFault(FakeFaultKind.ModbusException, 6);
        await Assert.ThrowsAsync<DeviceException>(() => r.Master.WriteRegisterAsync(1, 0x1234, CancellationToken.None));
        Assert.Equal(1, r.Sim.RequestCount); // E27: 뒤따르는 읽기 전
        r.Sim.Fault = FakeFault.None;
        Assert.Equal(new ushort[] { 0 }, await r.Master.ReadRegistersAsync(ModbusArea.Holding, 1, 1, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoResponse_RetriesThenTimeout(bool tcp)
    {
        await using var r = new Rig(tcp, retries: 1);
        r.Sim.Fault = new FakeFault(FakeFaultKind.NoResponse);
        var e = await Assert.ThrowsAsync<DeviceException>(() => r.Master.ReadRegistersAsync(ModbusArea.Input, 10, 1, CancellationToken.None));
        Assert.Equal(DeviceErrorKind.Timeout, e.Kind);
        Assert.Equal(1 + 1, r.Sim.RequestCount); // E26: 총 송신 = 1 + retries(1)
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrongTransaction_DroppedAndCounted_ThenTimeout(bool tcp)
    {
        await using var r = new Rig(tcp, retries: 0);
        r.Sim.Fault = new FakeFault(FakeFaultKind.WrongTransaction);
        var e = await Assert.ThrowsAsync<DeviceException>(() => r.Master.ReadRegistersAsync(ModbusArea.Input, 10, 1, CancellationToken.None));
        Assert.Equal(DeviceErrorKind.Timeout, e.Kind);
        Assert.True(r.Master.MismatchCount >= 1); // TCP: 다른 트랜잭션, RTU: 다른 슬레이브 주소
        Assert.Equal(1, r.Sim.RequestCount); // E28: 다른 응답은 버리고 대기, retries 0 → 재송신 없음
    }

    [Fact]
    public async Task RtuCorruptCrc_Counted()
    {
        await using var r = new Rig(false, retries: 0);
        r.Sim.Fault = new FakeFault(FakeFaultKind.CorruptCrc);
        await Assert.ThrowsAsync<DeviceException>(() => r.Master.ReadRegistersAsync(ModbusArea.Input, 10, 1, CancellationToken.None));
        Assert.True(r.Master.MismatchCount >= 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Disconnect_PendingFails(bool tcp)
    {
        await using var r = new Rig(tcp);
        r.Sim.Fault = new FakeFault(FakeFaultKind.Disconnect);
        var e = await Assert.ThrowsAsync<DeviceException>(() => r.Master.ReadRegistersAsync(ModbusArea.Input, 10, 1, CancellationToken.None));
        Assert.Equal(DeviceErrorKind.Disconnected, e.Kind);
        Assert.False(r.Transport.IsOpen);
    }

    [Fact]
    public async Task LateRtuResponse_NotMistakenForNext()
    {
        await using var r = new Rig(false, retries: 0);
        const ushort freqAddr = 10; // Freq
        r.Sim.Set(ModbusArea.Holding, 1, 0x1122); // SetFreq

        // 타임아웃(50) + 늦은 응답 대기(50) 뒤, 버리는 구간(50) 안에 도착 → 다음 요청 값으로 쓰지 않음
        r.Sim.Fault = new FakeFault(FakeFaultKind.Delay, 125);
        await Assert.ThrowsAsync<DeviceException>(() => r.Master.ReadRegistersAsync(ModbusArea.Input, freqAddr, 1, CancellationToken.None));

        r.Sim.Fault = new FakeFault(FakeFaultKind.Delay, 20);
        Assert.Equal(new ushort[] { 0x1122 }, await r.Master.ReadRegistersAsync(ModbusArea.Holding, 1, 1, CancellationToken.None));
    }

    [Fact]
    public async Task LateRtuResponse_SameRequest_Accepted()
    {
        // 타임아웃 뒤 한 번 더 기다리는 동안 온 같은 요청의 응답은 받음 (예전엔 버리고 실패)
        await using var r = new Rig(false, retries: 0);
        r.Sim.Set(ModbusArea.Holding, 1, 0x1122); // SetFreq
        r.Sim.Fault = new FakeFault(FakeFaultKind.Delay, 75);
        Assert.Equal(new ushort[] { 0x1122 }, await r.Master.ReadRegistersAsync(ModbusArea.Holding, 1, 1, CancellationToken.None));
    }

    [Fact]
    public async Task RtuCancelledDuringLateWait_LateResponseNotReturnedForNext()
    {
        // 타임아웃(50) 뒤 늦은 응답 대기 중 취소 → 그 응답(지연 90)이 다음 요청 값으로 쓰이면 안 됨
        await using var r = new Rig(false, retries: 0);
        r.Sim.Set(ModbusArea.Holding, 0, 1); // RunCmd
        r.Sim.Set(ModbusArea.Holding, 1, 2); // SetFreq
        r.Sim.Fault = new FakeFault(FakeFaultKind.Delay, 90);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(70));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.Master.ReadRegistersAsync(ModbusArea.Holding, 0, 1, cts.Token));

        r.Sim.Fault = new FakeFault(FakeFaultKind.Delay, 30);
        Assert.Equal(new ushort[] { 2 }, await r.Master.ReadRegistersAsync(ModbusArea.Holding, 1, 1, CancellationToken.None));
    }

    [Fact]
    public async Task SlowRtuSlave_RetriedResponses_NeverReturnedForOtherRequest()
    {
        // 장치가 2×타임아웃보다 늦게 응답 → 재시도한 요청들의 응답이 줄줄이 옴. 다른 레지스터 값으로 섞이면 안 됨
        // 앱 RTU 기본 타임아웃 200ms, 지연 900ms: 옛 로직은 12번 중 10번 틀린 값 (짧은 타임아웃은 Windows 타이머 단위에 묻혀 재현 안 됨). 몇 초 걸림
        await using var r = new Rig(false, retries: 2, timeout: TimeSpan.FromMilliseconds(200));
        r.Sim.Set(ModbusArea.Holding, 0, 1); // RunCmd
        r.Sim.Set(ModbusArea.Holding, 1, 2); // SetFreq
        var wrong = new List<string>();
        foreach (int delay in new[] { 900 })
        for (int i = 0; i < 4; i++)
        {
            r.Sim.Fault = new FakeFault(FakeFaultKind.Delay, delay);
            ushort addr = (ushort)(i % 2);
            try
            {
                var v = await r.Master.ReadRegistersAsync(ModbusArea.Holding, addr, 1, CancellationToken.None);
                if (v[0] != (addr == 0 ? 1 : 2))
                    wrong.Add($"지연 {delay}ms HR{addr}={v[0]}");
            }
            catch (DeviceException e) when (e.Kind == DeviceErrorKind.Timeout)
            {
                // 느린 장치는 타임아웃이어도 됨 (틀린 값만 안 됨)
            }
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public async Task ConcurrentRequests_Serialized()
    {
        await using var r = new Rig(true);
        var tasks = Enumerable.Range(0, 20).Select(i => r.Master.WriteRegisterAsync(1, (ushort)i, CancellationToken.None)).ToList();
        await Task.WhenAll(tasks);
        Assert.Equal(20, tasks.Count(t => t.IsCompletedSuccessfully));
    }

    [Fact]
    public async Task CountOutOfRange_RejectedBeforeSend()
    {
        await using var r = new Rig(true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => r.Master.ReadRegistersAsync(ModbusArea.Holding, 0, 126, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => r.Master.ReadBitsAsync(ModbusArea.Holding, 0, 1, CancellationToken.None));
        Assert.Equal(0, r.Sim.RequestCount);
    }
}
