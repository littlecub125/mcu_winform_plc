using Hmi.Ap.Plc;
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
    const int CommandTimeoutMs = 2000; // H03

    readonly IPlcView view;
    readonly bool hmiLink;
    readonly AlarmBook alarms = new();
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

        // 폴링 루프 전용
        public ushort Heartbeat;
        public int LastState = -1;
        public long StateSince;

        // 명령 (UI·폴링 양쪽, Cmd로 보호). shortcut: 시작 SeqNo 무작위, 재접속 직후 같은 값일 확률 1/65535
        public readonly object Cmd = new();
        public ushort Seq = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        public ushort? Pending;
        public PlcCommand PendingCmd;
        public long PendingDeadline;
    }

    // hmiLink: IF-03·04 사용 (Heartbeat 쓰기, 상태 해석·알람·명령). 끄면 레지스터 읽기·쓰기만
    public PlcPresenter(IPlcView view, Func<string, int, ITransport> transportFactory, byte unit,
        ushort inputStart, ushort inputCount, ushort holdingStart, ushort holdingCount,
        TimeSpan period, TimeSpan timeout, int retries, int failLimit, bool hmiLink = false)
    {
        this.view = view;
        this.hmiLink = hmiLink;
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
        view.CommandRequested += OnCommand;
        view.ReadRequested += OnRead;
        view.AlarmAckRequested += OnAlarmAck;
        view.Closing += () => EndCurrent("끊김: 종료");
    }

    Session? Open()
    {
        Session? s;
        lock (sync)
            s = session;
        if (s is null || !s.Transport.IsOpen)
        {
            view.Post(() => view.ShowError("연결 안 됨"));
            return null;
        }
        return s;
    }

    // 정지·즉시 정지는 응답 대기 중이어도 바로 보냄 (앞 명령 추적은 버림)
    void OnCommand(PlcCommand cmd, ushort param)
    {
        if (Open() is not { } s)
            return;
        ushort seq;
        lock (s.Cmd)
        {
            if (s.Pending is not null && cmd is not (PlcCommand.Stop or PlcCommand.EStop))
            {
                Post(s, () => view.ShowCommand($"{PlcCommandText.Name(s.PendingCmd)} 응답 대기 중", true));
                return;
            }
            s.Seq = s.Seq == ushort.MaxValue ? (ushort)1 : (ushort)(s.Seq + 1); // 0은 PLC가 '명령 없음'으로 볼 수 있어 건너뜀
            seq = s.Seq;
            s.Pending = seq;
            s.PendingCmd = cmd;
            s.PendingDeadline = Environment.TickCount64 + CommandTimeoutMs;
        }
        Log.Info($"PLC 명령 {cmd} param={param} seq={seq}");
        Post(s, () => view.ShowCommand($"{PlcCommandText.Name(cmd)} 전송 (seq {seq})", true));
        _ = SendCommandAsync(s, cmd, param, seq);
    }

    async Task SendCommandAsync(Session s, PlcCommand cmd, ushort param, ushort seq)
    {
        try
        {
            // 코드·파라미터·SeqNo를 한 번에 (PLC가 SeqNo 변화만 보고 실행하므로 앞 두 값이 먼저 있어야 함)
            await s.Master.WriteRegistersAsync(PlcMap.CmdCode, [(ushort)cmd, param, seq], s.Cts.Token).ConfigureAwait(false);
            Interlocked.Exchange(ref s.Fails, 0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            lock (s.Cmd)
                if (s.Pending == seq)
                    s.Pending = null;
            Post(s, () => view.ShowCommand($"{PlcCommandText.Name(cmd)} 전송 실패", false));
            OnError(s, e, $"명령 {cmd}");
        }
    }

    void OnRead(ModbusArea area, ushort start, ushort count)
    {
        if (Open() is { } s)
            _ = ReadAsync(s, area, start, count);
    }

    async Task ReadAsync(Session s, ModbusArea area, ushort start, ushort count)
    {
        try
        {
            ushort[] values = area is ModbusArea.Coil or ModbusArea.Discrete
                ? (await s.Master.ReadBitsAsync(area, start, count, s.Cts.Token).ConfigureAwait(false)).Select(b => b ? (ushort)1 : (ushort)0).ToArray()
                : await s.Master.ReadRegistersAsync(area, start, count, s.Cts.Token).ConfigureAwait(false);
            Interlocked.Exchange(ref s.Fails, 0);
            Post(s, () => view.ShowRead(area, start, values));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            OnError(s, e, $"직접 읽기 {PlcMap.Label(area, start)}");
        }
    }

    void OnAlarmAck()
    {
        if (alarms.Ack(DateTime.Now))
        {
            Log.Info("PLC 알람 확인");
            PostAlarms();
        }
    }

    void PostAlarms()
    {
        var snap = alarms.Snapshot();
        view.Post(() => view.ShowAlarms(snap));
    }

    // 폴링 루프에서. 상태 해석 → 알람 기록 → 명령 Ack 확인
    void OnStatus(Session s, ushort[] input)
    {
        long now = Environment.TickCount64;
        var st = PlcStatus.From(inputStart, input);
        if (st is not null)
        {
            if (st.State != s.LastState)
            {
                s.LastState = st.State;
                s.StateSince = now;
            }
            var inState = TimeSpan.FromMilliseconds(now - s.StateSince);
            bool alarmChanged = alarms.Update(st, DateTime.Now);
            Post(s, () => view.ShowStatus(st, inState));
            if (alarmChanged)
                PostAlarms();
        }

        string? done = null;
        lock (s.Cmd)
        {
            if (s.Pending is { } seq)
            {
                string name = PlcCommandText.Name(s.PendingCmd);
                if (st is not null && st.AckSeq == seq)
                {
                    string reason = PlcMap.RejectText(st.RejectReason);
                    done = $"{name} {PlcMap.ResultText(st.CmdResult)}" + (st.CmdResult == 1 && reason != "" ? $": {reason}" : "");
                    s.Pending = null;
                }
                else if (now > s.PendingDeadline)
                {
                    done = $"{name} 응답 없음 (H03)";
                    s.Pending = null;
                }
            }
        }
        if (done is not null)
        {
            Log.Info($"PLC 명령 결과: {done}");
            Post(s, () => view.ShowCommand(done, false));
        }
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
        if (hmiLink)
        {
            alarms.ResetSampling();
            PostAlarms();
        }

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
                    if (hmiLink)
                    {
                        OnStatus(s, input);
                        unchecked { s.Heartbeat++; }
                        await s.Master.WriteRegisterAsync(PlcMap.Heartbeat, s.Heartbeat, ct).ConfigureAwait(false); // 1초 멈추면 PLC A15
                    }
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
