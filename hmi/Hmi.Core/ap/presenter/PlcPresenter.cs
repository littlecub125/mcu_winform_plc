using Hmi.Ap.Util;
using Hmi.Hw.Device;
using Hmi.Hw.Device.Modbus;
using Hmi.Hw.Driver;

namespace Hmi.Ap.Presenter;

// PLC Modbus TCP 연결·폴링·단일 쓰기. 설비 판단 없음 (값을 읽고 쓰기만).
// 연결 1개 = Session 1개. 끝난 Session의 늦은 결과는 버림 (해제 뒤 다시 연결해도 섞이지 않게).
public sealed class PlcPresenter
{
    const string Device = "PLC";

    readonly IPlcView view;
    readonly Func<string, int, ITransport> transportFactory;
    readonly byte unit;
    readonly ushort inputStart, inputCount, holdingStart, holdingCount;
    readonly TimeSpan period, timeout;
    readonly int retries, failLimit;
    readonly object sync = new();
    Session? session;

    sealed class Session(ITransport transport, ModbusMaster master)
    {
        public ITransport Transport { get; } = transport;
        public ModbusMaster Master { get; } = master;
        public CancellationTokenSource Cts { get; } = new();
        public int Fails;  // E26 연속 횟수
        public int Ended;  // 0/1, End 한 번만
    }

    public PlcPresenter(IPlcView view, Func<string, int, ITransport> transportFactory, byte unit,
        ushort inputStart, ushort inputCount, ushort holdingStart, ushort holdingCount,
        TimeSpan period, TimeSpan timeout, int retries, int failLimit)
    {
        this.view = view;
        this.transportFactory = transportFactory;
        this.unit = unit;
        this.inputStart = inputStart;
        this.inputCount = inputCount;
        this.holdingStart = holdingStart;
        this.holdingCount = holdingCount;
        this.period = period;
        this.timeout = timeout;
        this.retries = retries;
        this.failLimit = failLimit;

        view.ConnectRequested += OnConnect;
        view.DisconnectRequested += () => EndCurrent("끊김: 해제");
        view.WriteRequested += OnWrite;
        view.Closing += () => EndCurrent("끊김: 종료");
    }

    void OnConnect(string host, int port)
    {
        Session s;
        lock (sync)
        {
            if (session is not null)
                return; // 연결 중·연결됨
            var t = transportFactory(host, port);
            s = new Session(t, new ModbusMaster(t, new ModbusTcpFramer(unit), Device, timeout, retries));
            session = s;
        }
        s.Transport.Disconnected += reason => End(s, $"끊김: {reason}", true);
        view.Post(() => view.ShowState(PlcState.Connecting, $"연결 중 {host}:{port}"));
        _ = RunAsync(s, $"{host}:{port}");
    }

    void OnWrite(ushort addr, ushort value)
    {
        Session? s;
        lock (sync)
            s = session;
        if (s is null || !s.Transport.IsOpen)
        {
            view.Post(() => view.ShowError("연결 안 됨"));
            return;
        }
        _ = WriteAsync(s, addr, value);
    }

    async Task RunAsync(Session s, string target)
    {
        var ct = s.Cts.Token;
        try
        {
            await s.Transport.OpenAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                await s.Transport.CloseAsync().ConfigureAwait(false); // Open 도중 해제됨: End의 Close는 이미 지나감
                return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return; // 해제·종료가 이미 정리
        }
        catch (Exception e)
        {
            Log.Error($"PLC 접속 실패 {target}: {e.Message}");
            End(s, $"끊김: 접속 실패 ({e.Message})", false);
            return;
        }

        Log.Info($"PLC 연결 {target}");
        Post(s, () => view.ShowState(PlcState.Connected, $"연결됨 {target}"));

        // 한 루프에서 순서대로 → 겹침 없음. 폴링이 주기보다 길면 PeriodicTimer가 밀린 틱을 하나로 합침 (건너뜀)
        using var timer = new PeriodicTimer(period);
        try
        {
            do
            {
                try
                {
                    var input = await s.Master.ReadRegistersAsync(ModbusArea.Input, inputStart, inputCount, ct).ConfigureAwait(false);
                    var holding = await s.Master.ReadRegistersAsync(ModbusArea.Holding, holdingStart, holdingCount, ct).ConfigureAwait(false);
                    Interlocked.Exchange(ref s.Fails, 0);
                    Post(s, () => view.ShowRegisters(inputStart, input, holdingStart, holding));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    OnError(s, e, "읽기");
                }
            }
            while (Volatile.Read(ref s.Ended) == 0 && await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // 해제·끊김
        }
    }

    async Task WriteAsync(Session s, ushort addr, ushort value)
    {
        try
        {
            await s.Master.WriteRegisterAsync(addr, value, s.Cts.Token).ConfigureAwait(false);
            Interlocked.Exchange(ref s.Fails, 0);
            Log.Info($"PLC 쓰기 HR{addr}={value}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            OnError(s, e, $"쓰기 HR{addr}={value}");
        }
    }

    // E26 연속 failLimit회 또는 끊김 → 정리. E27·그 밖 → 표시만, 폴링 계속
    void OnError(Session s, Exception e, string what)
    {
        if (e is DeviceException { Kind: DeviceErrorKind.Disconnected })
        {
            End(s, $"끊김: {e.Message}", true);
            return;
        }
        string code = e is DeviceException d ? d.Kind switch
        {
            DeviceErrorKind.Timeout => "E26",
            DeviceErrorKind.DeviceError => "E27",
            _ => "E28",
        } : "오류";
        Log.Error($"PLC {what} {code}: {e.Message}");
        if (e is DeviceException { Kind: DeviceErrorKind.Timeout } && Interlocked.Increment(ref s.Fails) >= failLimit)
        {
            End(s, $"끊김: 응답 없음 {failLimit}회 연속", true);
            return;
        }
        Post(s, () => view.ShowError($"{what} {code}: {e.Message}"));
    }

    void EndCurrent(string reason)
    {
        Session? s;
        lock (sync)
            s = session;
        if (s is not null)
            End(s, reason, true);
    }

    // 어느 스레드에서든. 취소 → 마스터·transport 정리 → "끊김" 표시. 두 번째 호출부터 무시
    void End(Session s, string reason, bool log)
    {
        if (Interlocked.Exchange(ref s.Ended, 1) != 0)
            return;
        lock (sync)
            if (session == s)
                session = null;
        s.Cts.Cancel();
        s.Master.Dispose();
        _ = s.Transport.CloseAsync(); // TcpTransport는 동기 완료. 기다리지 않음 (UI 스레드에서도 불림)
        if (log)
            Log.Info($"PLC {reason}");
        view.Post(() => view.ShowState(PlcState.Disconnected, reason));
    }

    // 끝난 Session의 결과는 화면에 안 올림
    void Post(Session s, Action a) => view.Post(() =>
    {
        if (Volatile.Read(ref s.Ended) == 0)
            a();
    });
}
