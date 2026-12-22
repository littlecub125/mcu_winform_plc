using System.Collections.Concurrent;
using System.Diagnostics;
using Hmi.Ap.Plc;
using Hmi.Ap.Presenter;
using Hmi.Hw.Device.Modbus;
using Hmi.Hw.Driver;
using Hmi.Tests.Fakes;
using Xunit.Abstractions;

namespace Hmi.Tests;

// UI 스레드 흉내: 전용 스레드 1개가 Post 큐를 순서대로 실행. Show*는 기록만, Post 밖이면 위반으로 기록
sealed class FakePlcView : IPlcView, IDisposable
{
    public sealed record Call(long Ms, string Kind, PlcState State, string Text, ushort[] Input, ushort[] Holding, object? Data = null);

    readonly BlockingCollection<Action> queue = new();
    readonly Thread ui;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly List<Call> calls = new();
    [ThreadStatic] static bool inPost;
    int violations;

    public event Action<string, int>? ConnectRequested;
    public event Action? DisconnectRequested;
    public event Action<ushort, ushort>? WriteRequested;
    public event Action<PlcCommand, ushort>? CommandRequested;
    public event Action<ModbusArea, ushort, ushort>? ReadRequested;
    public event Action? AlarmAckRequested;
    public event Action? Closing;

    public FakePlcView()
    {
        ui = new Thread(() =>
        {
            foreach (var a in queue.GetConsumingEnumerable())
            {
                inPost = true;
                try { a(); } finally { inPost = false; }
            }
        }) { IsBackground = true, Name = "FakeUi" };
        ui.Start();
    }

    public int Violations => Volatile.Read(ref violations);
    public long Now => clock.ElapsedMilliseconds;

    public void Post(Action action)
    {
        if (!queue.IsAddingCompleted)
            queue.Add(action);
    }

    // 이벤트는 UI 스레드에서 올림 (IPlcView 약속)
    public void Ui(Action a)
    {
        var done = new ManualResetEventSlim();
        queue.Add(() => { try { a(); } finally { done.Set(); } });
        Assert.True(done.Wait(2000), "UI 큐 막힘");
    }

    public void Connect() => Ui(() => ConnectRequested?.Invoke("fake", 502));
    public void Disconnect() => Ui(() => DisconnectRequested?.Invoke());
    public void Write(ushort a, ushort v) => Ui(() => WriteRequested?.Invoke(a, v));
    public void Close() => Ui(() => Closing?.Invoke());
    public void Command(PlcCommand c, ushort param = 0) => Ui(() => CommandRequested?.Invoke(c, param));
    public void Read(ModbusArea area, ushort start, ushort count) => Ui(() => ReadRequested?.Invoke(area, start, count));
    public void AckAlarms() => Ui(() => AlarmAckRequested?.Invoke());

    void Add(Call c)
    {
        if (!inPost || Thread.CurrentThread != ui)
            Interlocked.Increment(ref violations);
        lock (calls)
            calls.Add(c);
    }

    public void ShowState(PlcState state, string text) => Add(new(Now, "State", state, text, [], []));
    public void ShowRegisters(ushort inputStart, ushort[] input, ushort holdingStart, ushort[] holding) =>
        Add(new(Now, "Regs", default, $"{inputStart}/{holdingStart}", input, holding));
    public void ShowError(string text) => Add(new(Now, "Error", default, text, [], []));
    public void ShowStatus(PlcStatus status, TimeSpan inState) => Add(new(Now, "Status", default, "", [], [], status));
    public void ShowCommand(string text, bool busy) => Add(new(Now, busy ? "CmdBusy" : "CmdDone", default, text, [], []));
    public void ShowAlarms(IReadOnlyList<AlarmEntry> entries) => Add(new(Now, "Alarms", default, "", [], [], entries));
    public void ShowRead(ModbusArea area, ushort start, ushort[] values) => Add(new(Now, "Read", default, $"{area}/{start}", values, []));

    public List<Call> Calls
    {
        get { lock (calls) return calls.ToList(); }
    }

    public List<Call> States(PlcState s) => Calls.Where(c => c.Kind == "State" && c.State == s).ToList();

    // 조건이 참이 될 때까지 대기, 참이 된 시각(ms) 반환
    public long WaitFor(Func<List<Call>, bool> cond, int timeoutMs, string what)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (cond(Calls))
                return Now;
            Thread.Sleep(5);
        }
        Assert.Fail($"{timeoutMs} ms 안에 안 됨: {what}");
        return -1;
    }

    public void Dispose()
    {
        queue.CompleteAdding();
        ui.Join(1000);
    }
}

// 접속 실패용
sealed class FailingTransport : ITransport
{
    public Task OpenAsync(CancellationToken ct) => Task.FromException(new IOException("접속 거부"));
    public Task CloseAsync() => Task.CompletedTask;
    public bool IsOpen => false;
    public void Write(ReadOnlySpan<byte> data) { }
    public event Action<byte[]>? BytesReceived { add { } remove { } }
    public event Action<string>? Disconnected { add { } remove { } }
    public ValueTask DisposeAsync() => default;
}

// WBS 5.x PlcPresenter. Input 10~15, Holding 0~3, 주기 50 ms, timeout 100 ms, retries 1, failLimit 3
public class PlcPresenterTests : IDisposable
{
    readonly FakePlcView view = new();
    readonly FakeModbusSlave slave = new(tcp: true);
    readonly Queue<ITransport> next = new();
    int factoryCalls;

    readonly ITestOutputHelper output;

    public PlcPresenterTests(ITestOutputHelper output)
    {
        this.output = output;
        slave.Define(ModbusArea.Input, 10, 6); // 기본 맵에 Input 11 없음 (보고의 Q1)
        _ = new PlcPresenter(view, (_, _) =>
        {
            Interlocked.Increment(ref factoryCalls);
            lock (next)
                return next.Count > 0 ? next.Dequeue() : slave;
        }, 1, 10, 6, 0, 4, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), 1, 3);
    }

    public void Dispose()
    {
        try
        {
            view.Close();
            Thread.Sleep(20);
            Assert.Equal(0, view.Violations); // P7: 모든 시험에서 Show*는 Post(UI 스레드) 안
        }
        finally
        {
            view.Dispose();
        }
    }

    static bool HasRegs(List<FakePlcView.Call> c, Func<FakePlcView.Call, bool> p) => c.Any(x => x.Kind == "Regs" && p(x));

    void ConnectAndFirstRegs()
    {
        view.Connect();
        view.WaitFor(c => HasRegs(c, _ => true), 1000, "첫 ShowRegisters");
    }

    [Fact]
    public void P1_Connect_ShowsConnected_ThenSetValuesWithin1s()
    {
        view.Connect();
        view.WaitFor(c => view.States(PlcState.Connected).Count == 1, 1000, "연결됨");
        var st = view.Calls.Where(c => c.Kind == "State").ToList();
        Assert.Equal(PlcState.Connecting, st[0].State);
        Assert.StartsWith("연결됨", st[1].Text);

        ushort[] input = [11, 12, 13, 14, 15, 16], holding = [21, 22, 23, 24];
        long t0 = view.Now;
        slave.Set(ModbusArea.Input, 10, input);
        slave.Set(ModbusArea.Holding, 0, holding);
        long t1 = view.WaitFor(c => HasRegs(c, r => r.Input.SequenceEqual(input) && r.Holding.SequenceEqual(holding)), 1000, "Set 값 반영");
        var regs = view.Calls.Last(c => c.Kind == "Regs");
        Assert.Equal("10/0", regs.Text);
        output.WriteLine($"측정 {t1 - t0} ms");
        Assert.InRange(t1 - t0, 0, 1000);
    }

    [Fact]
    public void P2_Write_AppliedToSlave_AndShownNextPoll()
    {
        ConnectAndFirstRegs();
        view.Write(1, 1234);
        view.WaitFor(_ => slave.Get(ModbusArea.Holding, 1)[0] == 1234, 1000, "slave HR1==1234");
        view.WaitFor(c => HasRegs(c, r => r.Holding[1] == 1234), 1000, "ShowRegisters HR1==1234");
        Assert.DoesNotContain(view.Calls, c => c.Kind == "Error");
    }

    [Fact]
    public void P3_NoResponse_3Fails_DisconnectedOnce_ThenNoRequests()
    {
        ConnectAndFirstRegs();
        int rc0 = slave.RequestCount;
        long t0 = view.Now;
        slave.Fault = new FakeFault(FakeFaultKind.NoResponse);
        long t1 = view.WaitFor(c => view.States(PlcState.Disconnected).Count > 0, 2000, "Disconnected");
        int rcEnd = slave.RequestCount;
        Thread.Sleep(300);
        Assert.Single(view.States(PlcState.Disconnected));
        Assert.Equal(rcEnd, slave.RequestCount);
        // 실패 3회 × (첫 송신 + 재시도 1) = 6, FC03 생략. 폴링 중이던 FC03 1건이 걸칠 수 있어 +1 허용
        Assert.InRange(rcEnd - rc0, 6, 7);
        Assert.False(slave.IsOpen);
        output.WriteLine($"측정 {t1 - t0} ms");
        Assert.InRange(t1 - t0, 550, 1000); // 3 × 2 × 100 ms + 주기
    }

    [Fact]
    public void P4_Disconnect_ShowsDisconnectedWithin1s()
    {
        ConnectAndFirstRegs();
        long t0 = view.Now;
        slave.Fault = new FakeFault(FakeFaultKind.Disconnect);
        long t1 = view.WaitFor(c => view.States(PlcState.Disconnected).Count > 0, 1000, "Disconnected");
        Thread.Sleep(200);
        Assert.Single(view.States(PlcState.Disconnected));
        output.WriteLine($"측정 {t1 - t0} ms");
        Assert.InRange(t1 - t0, 0, 1000);
    }

    [Fact]
    public void P5_ModbusException_ShowErrorOnly_KeepsConnected_RecoversAfterClear()
    {
        ConnectAndFirstRegs();
        slave.Fault = new FakeFault(FakeFaultKind.ModbusException, 4);
        view.WaitFor(c => c.Count(x => x.Kind == "Error" && x.Text.Contains("E27")) >= 3, 1000, "E27 ShowError 3회");
        Assert.Empty(view.States(PlcState.Disconnected));

        slave.Fault = FakeFault.None;
        slave.Set(ModbusArea.Input, 10, 777);
        view.WaitFor(c => HasRegs(c, r => r.Input[0] == 777), 1000, "Fault 해제 뒤 갱신");
        Assert.Empty(view.States(PlcState.Disconnected));
        Assert.Equal(PlcState.Connected, view.Calls.Last(c => c.Kind == "State").State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void P6_DisconnectOrClosing_StopsPolling_NoViewCallsAfter(bool closing)
    {
        ConnectAndFirstRegs();
        if (closing)
            view.Close();
        else
            view.Disconnect();
        view.WaitFor(c => view.States(PlcState.Disconnected).Count > 0, 500, "Disconnected");
        Thread.Sleep(50); // 이미 보낸 요청 1건 정리
        int rc = slave.RequestCount;
        int n = view.Calls.Count;
        Thread.Sleep(300);
        Assert.Equal(rc, slave.RequestCount);
        Assert.Equal(n, view.Calls.Count);
        Assert.Equal("State", view.Calls[^1].Kind);
        Assert.Equal(PlcState.Disconnected, view.Calls[^1].State);
        Assert.False(slave.IsOpen);
    }

    [Fact]
    public void P7_MixedScenario_AllShowCallsInsidePost()
    {
        view.Write(1, 1); // 연결 전 쓰기
        ConnectAndFirstRegs();
        view.Write(1, 5);
        slave.Fault = new FakeFault(FakeFaultKind.ModbusException, 2);
        view.WaitFor(c => c.Any(x => x.Kind == "Error" && x.Text.Contains("E27")), 1000, "E27");
        slave.Fault = new FakeFault(FakeFaultKind.Disconnect);
        view.WaitFor(c => view.States(PlcState.Disconnected).Count > 0, 1000, "Disconnected");
        Assert.Equal(0, view.Violations);
    }

    [Fact]
    public void P8_SlowerThanPeriod_NoOverlap()
    {
        ConnectAndFirstRegs();
        slave.Fault = new FakeFault(FakeFaultKind.Delay, 80); // 주기 50 < 지연 80 < timeout 100
        int regs0 = view.Calls.Count(c => c.Kind == "Regs");
        for (ushort i = 0; i < 5; i++)
        {
            view.Write(0, i); // 폴링과 동시 쓰기
            Thread.Sleep(100);
        }
        Assert.Equal(1, slave.MaxInFlight);
        Assert.True(view.Calls.Count(c => c.Kind == "Regs") > regs0, "지연 중 갱신 없음");
        Assert.DoesNotContain(view.Calls, c => c.Kind == "Error");
        Assert.Empty(view.States(PlcState.Disconnected));
    }

    [Fact]
    public void X1_WriteWhileDisconnected_ShowsError_NoRequest()
    {
        view.Write(1, 99);
        view.WaitFor(c => c.Any(x => x.Kind == "Error" && x.Text == "연결 안 됨"), 500, "연결 안 됨");
        Assert.Equal(0, slave.RequestCount);
    }

    [Fact]
    public void X2_WriteReadOnlyAddress_E27_KeepsPolling()
    {
        ConnectAndFirstRegs();
        view.Write(10, 1); // Input 영역 주소, Holding 10은 정의 안 됨 → 예외 02
        view.WaitFor(c => c.Any(x => x.Kind == "Error" && x.Text.Contains("E27")), 1000, "쓰기 E27");
        int n = view.Calls.Count(c => c.Kind == "Regs");
        view.WaitFor(c => c.Count(x => x.Kind == "Regs") > n, 500, "폴링 계속");
        Assert.Empty(view.States(PlcState.Disconnected));
    }

    [Fact]
    public void X3_Reconnect_NewTransport_NoStaleValues()
    {
        ConnectAndFirstRegs();
        view.Disconnect();
        view.WaitFor(c => view.States(PlcState.Disconnected).Count == 1, 500, "해제");
        var s2 = new FakeModbusSlave(tcp: true);
        s2.Define(ModbusArea.Input, 10, 6);
        s2.Set(ModbusArea.Input, 10, 4242);
        lock (next)
            next.Enqueue(s2);
        int n = view.Calls.Count;
        view.Connect();
        view.WaitFor(c => c.Skip(n).Any(x => x.Kind == "Regs"), 1000, "재연결 뒤 갱신");
        Assert.All(view.Calls.Skip(n).Where(x => x.Kind == "Regs"), r => Assert.Equal(4242, r.Input[0]));
        Assert.Equal(2, view.States(PlcState.Connected).Count);
    }

    [Fact]
    public void X4_DoubleConnect_Ignored()
    {
        view.Connect();
        view.Connect();
        view.WaitFor(c => HasRegs(c, _ => true), 1000, "갱신");
        Assert.Equal(1, factoryCalls);
        Assert.Single(view.States(PlcState.Connecting));
    }

    [Fact]
    public void X5_OpenFails_ShowsDisconnected_CanRetry()
    {
        lock (next)
            next.Enqueue(new FailingTransport());
        view.Connect();
        view.WaitFor(c => view.States(PlcState.Disconnected).Any(x => x.Text.Contains("접속 실패")), 500, "접속 실패");
        Assert.Empty(view.States(PlcState.Connected));
        ConnectAndFirstRegs(); // 다음 시도는 slave
    }

    [Fact]
    public void X6_DisconnectDuringOpen_TransportNotLeftOpen()
    {
        lock (next)
            next.Enqueue(new SlowOpenTransport(slave, 200));
        view.Connect();
        view.Disconnect(); // 접속 중 해제
        view.WaitFor(c => view.States(PlcState.Disconnected).Count > 0, 500, "Disconnected");
        Thread.Sleep(400); // 느린 Open이 끝난 뒤
        Assert.Empty(view.States(PlcState.Connected));
        Assert.False(slave.IsOpen, "해제 뒤 늦게 끝난 Open으로 연결이 열린 채 남음");
    }

    [Fact]
    public void X7_SuccessResetsE26Count()
    {
        ConnectAndFirstRegs();
        for (int round = 0; round < 3; round++)
        {
            int rc0 = slave.RequestCount;
            slave.Fault = new FakeFault(FakeFaultKind.NoResponse);
            view.WaitFor(_ => slave.RequestCount >= rc0 + 4, 1500, $"{round}회차 실패 2회 송신"); // 2회 실패 × 2 송신
            slave.Fault = FakeFault.None;
            int n = view.Calls.Count(c => c.Kind == "Regs");
            view.WaitFor(c => c.Count(x => x.Kind == "Regs") > n, 1000, $"{round}회차 성공");
        }
        Assert.Empty(view.States(PlcState.Disconnected));
    }
}

// Open이 ct를 무시하고 늦게 끝나는 transport (TcpTransport의 ConnectAsync 완료 ~ conn 설정 사이 창을 넓혀 재현)
sealed class SlowOpenTransport(FakeModbusSlave inner, int delayMs) : ITransport
{
    public async Task OpenAsync(CancellationToken ct)
    {
        await Task.Delay(delayMs);
        await inner.OpenAsync(default);
    }
    public Task CloseAsync() => inner.CloseAsync();
    public bool IsOpen => inner.IsOpen;
    public void Write(ReadOnlySpan<byte> data) => inner.Write(data);
    public event Action<byte[]>? BytesReceived { add => inner.BytesReceived += value; remove => inner.BytesReceived -= value; }
    public event Action<string>? Disconnected { add => inner.Disconnected += value; remove => inner.Disconnected -= value; }
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

// 실제 앱 타이밍(Program.cs: 주기 200 ms, timeout 200 ms, 재시도 0, 실패한도 3)으로 끊김 판정 1 s 이내
public class PlcTimingTests : IDisposable
{
    readonly FakePlcView view = new();
    readonly FakeModbusSlave slave = new(tcp: true);
    readonly ITestOutputHelper output;

    public PlcTimingTests(ITestOutputHelper output)
    {
        this.output = output;
        _ = new PlcPresenter(view, (_, _) => slave, 1, 10, 1, 0, 4,
            TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200), 0, 3);
    }

    public void Dispose()
    {
        view.Close();
        Thread.Sleep(20);
        view.Dispose();
    }

    [Fact]
    public void NoResponse_AppTiming_DisconnectedWithin1s()
    {
        view.Connect();
        view.WaitFor(c => c.Any(x => x.Kind == "Regs"), 2000, "첫 ShowRegisters");
        long t0 = view.Now;
        slave.Fault = new FakeFault(FakeFaultKind.NoResponse);
        long t1 = view.WaitFor(c => view.States(PlcState.Disconnected).Count > 0, 2000, "Disconnected");
        output.WriteLine($"측정 {t1 - t0} ms");
        Assert.InRange(t1 - t0, 0, 1000);
    }
}
