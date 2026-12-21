using Hmi.Hw.Driver;

namespace Hmi.Hw.Device.Modbus;

// 요청 1개씩. 타임아웃만 재시도 (E26), 예외 응답은 재시도 안 함 (E27), 다른 응답은 버리고 계속 대기 (E28).
// RTU(요청 번호 없음): 타임아웃 뒤 한 번 더 기다리며 같은 요청의 늦은 응답은 받고, 다시 보낸 뒤 성공하면 잰 장치 지연만큼,
// 최종 실패·취소 뒤엔 응답 대기 시간만큼 수신을 버림 (늦은 응답이 다른 요청 값으로 섞이지 않게).
// shortcut: 장치 지연이 (재시도+1)×2×타임아웃보다 길면 최종 실패 뒤 늦은 응답이 섞일 수 있음 → settings timeoutMs를 늘림
public sealed class ModbusMaster : IDisposable
{
    readonly ITransport transport;
    readonly IModbusFramer framer;
    readonly string device;
    readonly TimeSpan timeout;
    readonly int retries;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly object sync = new();
    Pending? pending;
    bool draining;
    long drainUntil; // Environment.TickCount64
    int rejected;    // 프레임은 맞지만 이 요청의 응답이 아닌 것

    sealed class Pending(byte[] request)
    {
        public byte[] Request { get; } = request;
        public int ExpectedLength { get; } = ModbusPdu.ResponseLength(request);
        public TaskCompletionSource<byte[]> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public ModbusMaster(ITransport transport, IModbusFramer framer, string device, TimeSpan timeout, int retries)
    {
        this.transport = transport;
        this.framer = framer;
        this.device = device;
        this.timeout = timeout;
        this.retries = retries;
        transport.BytesReceived += OnBytes;
        transport.Disconnected += OnDisconnected;
    }

    public int MismatchCount
    {
        get
        {
            lock (sync)
                return framer.MismatchCount + rejected;
        }
    }

    public async Task<bool[]> ReadBitsAsync(ModbusArea area, ushort addr, ushort count, CancellationToken ct)
    {
        if (count < 1 || count > ModbusPdu.MaxReadBits)
            throw new ArgumentOutOfRangeException(nameof(count));
        byte fc = area switch
        {
            ModbusArea.Coil => ModbusPdu.ReadCoils,
            ModbusArea.Discrete => ModbusPdu.ReadDiscreteInputs,
            _ => throw new ArgumentException($"비트 영역 아님: {area}"),
        };
        var r = await RequestAsync(ModbusPdu.Read(fc, addr, count), ct).ConfigureAwait(false);
        return ModbusPdu.ParseBits(r, count);
    }

    public async Task<ushort[]> ReadRegistersAsync(ModbusArea area, ushort addr, ushort count, CancellationToken ct)
    {
        if (count < 1 || count > ModbusPdu.MaxReadRegisters)
            throw new ArgumentOutOfRangeException(nameof(count));
        byte fc = area switch
        {
            ModbusArea.Holding => ModbusPdu.ReadHoldingRegisters,
            ModbusArea.Input => ModbusPdu.ReadInputRegisters,
            _ => throw new ArgumentException($"레지스터 영역 아님: {area}"),
        };
        var r = await RequestAsync(ModbusPdu.Read(fc, addr, count), ct).ConfigureAwait(false);
        return ModbusPdu.ParseRegisters(r, count);
    }

    public Task WriteCoilAsync(ushort addr, bool on, CancellationToken ct) => RequestAsync(ModbusPdu.WriteCoil(addr, on), ct);

    public Task WriteRegisterAsync(ushort addr, ushort value, CancellationToken ct) => RequestAsync(ModbusPdu.WriteRegister(addr, value), ct);

    public Task WriteCoilsAsync(ushort addr, IReadOnlyList<bool> values, CancellationToken ct)
    {
        if (values.Count < 1 || values.Count > ModbusPdu.MaxWriteBits)
            throw new ArgumentOutOfRangeException(nameof(values));
        return RequestAsync(ModbusPdu.WriteCoils(addr, values), ct);
    }

    public Task WriteRegistersAsync(ushort addr, IReadOnlyList<ushort> values, CancellationToken ct)
    {
        if (values.Count < 1 || values.Count > ModbusPdu.MaxWriteRegisters)
            throw new ArgumentOutOfRangeException(nameof(values));
        return RequestAsync(ModbusPdu.WriteRegisters(addr, values), ct);
    }

    public void Dispose()
    {
        transport.BytesReceived -= OnBytes;
        transport.Disconnected -= OnDisconnected;
        OnDisconnected("마스터 해제");
    }

    // 반환 = 정상 응답 PDU
    async Task<byte[]> RequestAsync(byte[] pdu, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await FinishDrainAsync(ct).ConfigureAwait(false);
            bool rtu = framer.InterFrameGap > TimeSpan.Zero;
            long firstSend = 0, lastSend = 0;
            try
            {
            for (int attempt = 0; ; attempt++)
            {
                if (rtu)
                    await Task.Delay(framer.InterFrameGap, ct).ConfigureAwait(false);

                var p = new Pending(pdu);
                byte[] frame;
                lock (sync)
                {
                    pending = p;
                    frame = framer.Encode(pdu);
                }
                try
                {
                    if (!transport.IsOpen)
                        throw Disconnected("연결 안 됨");
                    transport.Write(frame);
                    lastSend = Environment.TickCount64;
                    if (attempt == 0)
                        firstSend = lastSend;

                    byte[] response;
                    try
                    {
                        response = await p.Tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
                    }
                    catch (TimeoutException) when (rtu)
                    {
                        // RTU: 타임아웃 뒤 한 번 더 기다리며 같은 요청의 늦은 응답은 받음 (예전엔 이 시간 동안 버렸음)
                        try
                        {
                            response = await p.Tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
                        }
                        catch (TimeoutException)
                        {
                            lock (sync)
                            {
                                pending = null;
                                framer.Reset();
                            }
                            if (attempt >= retries)
                            {
                                // 보낸 요청들의 응답이 아직 올 수 있음 → 다음 요청 전에 버림
                                StartDrain();
                                throw new DeviceException(DeviceErrorKind.Timeout, device, null, $"응답 없음 (FC 0x{pdu[0]:X2}, 재시도 {retries})");
                            }
                            continue;
                        }
                    }
                    catch (TimeoutException)
                    {
                        StartDrain(); // TCP: 늦은 응답은 트랜잭션 ID로 걸러짐
                        if (attempt >= retries)
                            throw new DeviceException(DeviceErrorKind.Timeout, device, null, $"응답 없음 (FC 0x{pdu[0]:X2}, 재시도 {retries})");
                        continue;
                    }
                    catch (OperationCanceledException)
                    {
                        StartDrain();
                        throw;
                    }

                    // RTU에서 다시 보낸 뒤 성공: 응답이 어느 요청 것인지 모르므로 가장 먼저 보낸 요청 것으로 보고 장치 지연을 잼.
                    // 나머지 요청의 응답이 그만큼 늦게 올 수 있어 다음 요청 전에 버림 (늦은 응답이 다른 요청 값으로 섞이지 않게)
                    if (rtu && attempt > 0)
                    {
                        long now = Environment.TickCount64;
                        lock (sync)
                        {
                            draining = true;
                            drainUntil = lastSend + (now - firstSend) + (long)timeout.TotalMilliseconds;
                            framer.Reset();
                        }
                    }

                    if (ModbusPdu.IsException(response))
                        throw new DeviceException(DeviceErrorKind.DeviceError, device, response[1], ModbusPdu.ExceptionText(response[1]));
                    return response;
                }
                finally
                {
                    lock (sync)
                        if (pending == p)
                            pending = null;
                }
            }
            }
            catch (Exception e) when (rtu && firstSend != 0 && e is not DeviceException { Kind: DeviceErrorKind.DeviceError })
            {
                // RTU에서 보낸 뒤 취소·쓰기 실패·타임아웃으로 끝남: 보낸 요청의 응답이 아직 올 수 있어 다음 요청 전에 버림
                // (장치 예외 응답은 장치가 답한 것이라 제외. 다시 보낸 뒤면 위에서 이미 버리기를 걸었음)
                StartDrain();
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    // TCP는 트랜잭션 ID로 늦은 응답이 걸러져 대기 버림 불필요 (RTU만)
    void StartDrain()
    {
        lock (sync)
        {
            pending = null;
            framer.Reset();
            if (framer.InterFrameGap == TimeSpan.Zero)
                return;
            draining = true;
            drainUntil = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            framer.Reset();
        }
    }

    async Task FinishDrainAsync(CancellationToken ct)
    {
        long remaining;
        lock (sync)
        {
            if (!draining)
                return;
            remaining = drainUntil - Environment.TickCount64;
        }
        if (remaining > 0)
            await Task.Delay(TimeSpan.FromMilliseconds(remaining), ct).ConfigureAwait(false);
        lock (sync)
        {
            draining = false;
            framer.Reset();
        }
    }

    void OnBytes(byte[] data)
    {
        lock (sync)
        {
            if (draining || pending is not { } p)
            {
                framer.Reset();
                return;
            }
            var chunk = (ReadOnlySpan<byte>)data;
            while (framer.Push(chunk, p.ExpectedLength) is { } response)
            {
                chunk = ReadOnlySpan<byte>.Empty;
                if (!ModbusPdu.Matches(p.Request, response))
                {
                    rejected++;
                    continue;
                }
                pending = null;
                p.Tcs.TrySetResult(response);
                return;
            }
        }
    }

    void OnDisconnected(string reason)
    {
        lock (sync)
        {
            pending?.Tcs.TrySetException(Disconnected(reason));
            pending = null;
            framer.Reset();
        }
    }

    DeviceException Disconnected(string reason) => new(DeviceErrorKind.Disconnected, device, null, reason);
}
