// 사용 예: var s = new FakeModbusSlave(tcp: false); await s.OpenAsync(default); s.Fault = new FakeFault(FakeFaultKind.Delay, 125);
using System.Diagnostics;
using Hmi.Hw.Device.Modbus;
using Hmi.Hw.Driver;

namespace Hmi.Tests.Fakes;

// 원본 SimFaultKind 중 Modbus에 쓰던 것. Value = Delay ms 또는 ModbusException 코드
public enum FakeFaultKind { None, Delay, NoResponse, ModbusException, WrongTransaction, CorruptCrc, Disconnect }

public readonly record struct FakeFault(FakeFaultKind Kind, int Value = 0)
{
    public static FakeFault None => default;
}

// 시험 전용 Modbus 슬레이브 = ITransport. 원본 SimTransport + SimModbusDevice + ModbusMemoryMap 동작을 한 파일로.
// 메모리 맵은 원본 TestBoards.Inverter (TCP unit 1, RTU slave 3). 응답은 백그라운드에서 BytesReceived.
// shortcut: Write 1번 = 요청 프레임 1개로 봄 (ModbusMaster는 프레임을 한 번에 씀). 쪼개 쓰는 마스터를 시험하면 버퍼링 추가
public sealed class FakeModbusSlave : ITransport
{
    const int Space = 65_536;

    // 원본 TestBoards.InverterTcpXml: (영역, 주소, 레지스터 수, RW, 기본값)
    static readonly (ModbusArea Area, int Addr, int Width, bool Rw, ushort Default)[] InverterMap =
    [
        (ModbusArea.Holding, 0, 1, true, 0),     // RunCmd
        (ModbusArea.Holding, 1, 1, true, 0),     // SetFreq
        (ModbusArea.Holding, 2, 2, true, 0),     // Target int32
        (ModbusArea.Input, 10, 1, false, 5000),  // Freq
        (ModbusArea.Input, 12, 2, false, 0),     // Power float32
        (ModbusArea.Input, 14, 2, false, 0),     // PowerLE float32
        (ModbusArea.Coil, 0, 1, true, 0),        // Reset
        (ModbusArea.Coil, 5, 1, true, 0),        // Fan
        (ModbusArea.Discrete, 0, 1, false, 0),   // Fault
    ];

    readonly bool tcp;
    readonly object sync = new();
    readonly Dictionary<ModbusArea, ushort[]> mem = new();
    readonly Dictionary<ModbusArea, bool[]> defined = new();
    readonly Dictionary<ModbusArea, bool[]> writable = new();
    FakeFault fault;
    bool open;
    int generation;          // Open마다 증가. 이전 연결의 지연 응답이 새 연결로 들어오지 않게
    Task tail = Task.CompletedTask; // 응답 순서 보장 (지연이 줄어도 앞 요청보다 먼저 오지 않음)

    public event Action<byte[]>? BytesReceived;
    public event Action<string>? Disconnected;

    // Write 호출 수 (닫힘·fault 상관없이). 마스터 재시도 횟수 판정용
    public int RequestCount => Volatile.Read(ref requestCount);
    int requestCount;

    // 보낸 뒤 처리(응답·무응답·끊김) 끝나기 전 요청 수의 최댓값. 폴링 겹침 판정용
    public int MaxInFlight => Volatile.Read(ref maxInFlight);
    int inFlight, maxInFlight;

    public byte Unit { get; }

    public FakeModbusSlave(bool tcp, byte? unit = null)
    {
        this.tcp = tcp;
        Unit = unit ?? (tcp ? (byte)1 : (byte)3);
        foreach (var area in Enum.GetValues<ModbusArea>())
        {
            mem[area] = new ushort[Space];
            defined[area] = new bool[Space];
            writable[area] = new bool[Space];
        }
        foreach (var (area, addr, width, rw, def) in InverterMap)
        {
            Array.Fill(defined[area], true, addr, width);
            if (rw)
                Array.Fill(writable[area], true, addr, width);
            mem[area][addr] = def;
        }
    }

    // 다음에 처리하는 요청부터 적용. Delay는 Write 시점, 나머지는 처리 시점 값 (원본과 같음)
    public FakeFault Fault
    {
        get { lock (sync) return fault; }
        set { lock (sync) fault = value; }
    }

    // 원본 Sim.SetRaw/GetRaw 대응. 접근 권한·정의 여부 무시, 레지스터 값 그대로 (비트 영역은 0/1)
    public void Set(ModbusArea area, ushort addr, params ushort[] values)
    {
        lock (sync)
            for (int i = 0; i < values.Length; i++)
                mem[area][addr + i] = IsBit(area) ? (ushort)(values[i] != 0 ? 1 : 0) : values[i];
    }

    // 시험별로 정의 주소 추가 (기본 맵은 Input 11 미정의 → 연속 범위 읽기가 예외 02)
    public void Define(ModbusArea area, ushort addr, int count, bool rw = false)
    {
        lock (sync)
        {
            Array.Fill(defined[area], true, addr, count);
            if (rw)
                Array.Fill(writable[area], true, addr, count);
        }
    }

    public ushort[] Get(ModbusArea area, ushort addr, int count = 1)
    {
        lock (sync)
            return mem[area].AsSpan(addr, count).ToArray();
    }

    public bool IsOpen
    {
        get { lock (sync) return open; }
    }

    public Task OpenAsync(CancellationToken ct)
    {
        lock (sync)
        {
            open = true;
            generation++;
        }
        return Task.CompletedTask;
    }

    public Task CloseAsync()
    {
        lock (sync)
            open = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    public void Write(ReadOnlySpan<byte> data)
    {
        Interlocked.Increment(ref requestCount);
        var frame = data.ToArray();
        lock (sync)
        {
            if (!open)
                return;
            int gen = generation;
            maxInFlight = Math.Max(maxInFlight, ++inFlight);
            long due = Stopwatch.GetTimestamp() + (fault.Kind == FakeFaultKind.Delay ? fault.Value * Stopwatch.Frequency / 1000 : 0);
            tail = tail.ContinueWith(_ => DeliverAsync(frame, due, gen), TaskScheduler.Default).Unwrap();
        }
    }

    async Task DeliverAsync(byte[] frame, long due, int gen)
    {
        try
        {
            await DeliverCoreAsync(frame, due, gen).ConfigureAwait(false);
        }
        finally
        {
            lock (sync)
                inFlight--;
        }
    }

    async Task DeliverCoreAsync(byte[] frame, long due, int gen)
    {
        var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), due);
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait).ConfigureAwait(false);
        byte[]? reply;
        lock (sync)
        {
            if (!open || generation != gen)
                return;
            if (fault.Kind == FakeFaultKind.Disconnect)
            {
                open = false;
                reply = null;
            }
            else
            {
                reply = tcp ? ProcessTcp(frame, fault) : ProcessRtu(frame, fault);
                if (reply is null)
                    return;
            }
        }
        if (reply is null)
            Disconnected?.Invoke("가짜 슬레이브 끊김");
        else
            BytesReceived?.Invoke(reply);
    }

    byte[]? ProcessTcp(byte[] f, FakeFault fault)
    {
        if (f.Length < 8 || f[2] != 0 || f[3] != 0 || ModbusPdu.U16(f, 4) != f.Length - 6 || f[6] != Unit)
            return null;
        var pdu = ProcessPdu(f.AsSpan(7), fault);
        if (fault.Kind == FakeFaultKind.NoResponse)
            return null; // 처리(쓰기 반영)는 하고 응답만 안 보냄 (원본과 같음)
        int len = pdu.Length + 1;
        byte[] reply = [f[0], f[1], 0, 0, (byte)(len >> 8), (byte)len, Unit, .. pdu];
        if (fault.Kind == FakeFaultKind.WrongTransaction)
        {
            reply[0] ^= 0x55;
            reply[1] ^= 0x55;
        }
        return reply; // TCP에는 CRC가 없어 CorruptCrc는 정상 응답 (원본과 같음)
    }

    byte[]? ProcessRtu(byte[] f, FakeFault fault)
    {
        if (f.Length < 4 || ModbusCrc.Compute(f.AsSpan(0, f.Length - 2)) != (ushort)(f[^2] | (f[^1] << 8)))
            return null;
        byte addr = f[0];
        bool write = f[1] is ModbusPdu.WriteSingleCoil or ModbusPdu.WriteSingleRegister or ModbusPdu.WriteMultipleCoils or ModbusPdu.WriteMultipleRegisters;
        if (addr != Unit && !(addr == 0 && write))
            return null;
        var pdu = ProcessPdu(f.AsSpan(1, f.Length - 3), fault);
        if (addr == 0 || fault.Kind == FakeFaultKind.NoResponse)
            return null; // 브로드캐스트는 응답 없음
        byte[] reply = [fault.Kind == FakeFaultKind.WrongTransaction ? (byte)(Unit + 1) : Unit, .. pdu, 0, 0];
        ushort crc = ModbusCrc.Compute(reply.AsSpan(0, reply.Length - 2));
        reply[^2] = (byte)crc;
        reply[^1] = (byte)(crc >> 8);
        if (fault.Kind == FakeFaultKind.CorruptCrc)
            reply[^1] ^= 0xFF;
        return reply;
    }

    // 원본 ModbusMemoryMap.ProcessPdu와 같은 예외 규칙: 미지원 FC 01, 길이·개수 03, 미정의 주소·읽기 전용 쓰기 02
    byte[] ProcessPdu(ReadOnlySpan<byte> q, FakeFault fault)
    {
        byte fc = q[0];
        if (fault.Kind == FakeFaultKind.ModbusException)
            return Ex(fc, (byte)fault.Value); // 요청은 반영 안 함
        bool known = fc is ModbusPdu.ReadCoils or ModbusPdu.ReadDiscreteInputs or ModbusPdu.ReadHoldingRegisters or ModbusPdu.ReadInputRegisters
            or ModbusPdu.WriteSingleCoil or ModbusPdu.WriteSingleRegister or ModbusPdu.WriteMultipleCoils or ModbusPdu.WriteMultipleRegisters;
        if (!known)
            return Ex(fc, 1);
        if (q.Length < 5)
            return Ex(fc, 3);
        int addr = ModbusPdu.U16(q, 1);
        int n = ModbusPdu.U16(q, 3);
        switch (fc)
        {
            case ModbusPdu.ReadCoils or ModbusPdu.ReadDiscreteInputs:
            {
                var area = fc == ModbusPdu.ReadCoils ? ModbusArea.Coil : ModbusArea.Discrete;
                if (n < 1 || n > ModbusPdu.MaxReadBits)
                    return Ex(fc, 3);
                if (!All(defined[area], addr, n))
                    return Ex(fc, 2);
                var packed = ModbusPdu.PackBits(mem[area].AsSpan(addr, n).ToArray().Select(v => v != 0).ToArray());
                return [fc, (byte)packed.Length, .. packed];
            }
            case ModbusPdu.ReadHoldingRegisters or ModbusPdu.ReadInputRegisters:
            {
                var area = fc == ModbusPdu.ReadHoldingRegisters ? ModbusArea.Holding : ModbusArea.Input;
                if (n < 1 || n > ModbusPdu.MaxReadRegisters)
                    return Ex(fc, 3);
                if (!All(defined[area], addr, n))
                    return Ex(fc, 2);
                var r = new byte[2 + n * 2];
                r[0] = fc;
                r[1] = (byte)(n * 2);
                for (int i = 0; i < n; i++)
                {
                    r[2 + i * 2] = (byte)(mem[area][addr + i] >> 8);
                    r[3 + i * 2] = (byte)mem[area][addr + i];
                }
                return r;
            }
            case ModbusPdu.WriteSingleCoil:
                if (q.Length != 5 || (q[3] != 0 && q[3] != 0xFF) || q[4] != 0)
                    return Ex(fc, 3);
                if (!All(writable[ModbusArea.Coil], addr, 1))
                    return Ex(fc, 2);
                mem[ModbusArea.Coil][addr] = q[3] == 0xFF ? (ushort)1 : (ushort)0;
                return q.ToArray();
            case ModbusPdu.WriteSingleRegister:
                if (q.Length != 5)
                    return Ex(fc, 3);
                if (!All(writable[ModbusArea.Holding], addr, 1))
                    return Ex(fc, 2);
                mem[ModbusArea.Holding][addr] = (ushort)n;
                return q.ToArray();
            case ModbusPdu.WriteMultipleCoils:
                if (n < 1 || n > ModbusPdu.MaxWriteBits || q.Length < 6 || q[5] != (n + 7) / 8 || q.Length != 6 + q[5])
                    return Ex(fc, 3);
                if (!All(writable[ModbusArea.Coil], addr, n))
                    return Ex(fc, 2);
                for (int i = 0; i < n; i++)
                    mem[ModbusArea.Coil][addr + i] = (q[6 + i / 8] & (1 << (i % 8))) != 0 ? (ushort)1 : (ushort)0;
                return q[..5].ToArray();
            default: // WriteMultipleRegisters
                if (n < 1 || n > ModbusPdu.MaxWriteRegisters || q.Length < 6 || q[5] != n * 2 || q.Length != 6 + q[5])
                    return Ex(fc, 3);
                if (!All(writable[ModbusArea.Holding], addr, n))
                    return Ex(fc, 2);
                for (int i = 0; i < n; i++)
                    mem[ModbusArea.Holding][addr + i] = ModbusPdu.U16(q, 6 + i * 2);
                return q[..5].ToArray();
        }
    }

    static bool All(bool[] flags, int addr, int n) => addr + n <= Space && Array.IndexOf(flags, false, addr, n) < 0;

    static bool IsBit(ModbusArea area) => area is ModbusArea.Coil or ModbusArea.Discrete;

    static byte[] Ex(byte fc, byte code) => [(byte)(fc | ModbusPdu.ExceptionFlag), code];
}
