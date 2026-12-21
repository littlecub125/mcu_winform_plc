using System.IO.Ports;

namespace Hmi.Hw.Driver;

// UART·BT SPP 가상 COM·RS-485. 포트 하나 = 인스턴스 하나.
public sealed class SerialTransport : ITransport
{
    const int WriteTimeoutMs = 500; // BT SPP 끊김 시 무한 대기 방지

    readonly string portName;
    readonly int baudRate;
    readonly int dataBits;
    readonly Parity parity;
    readonly StopBits stopBits;
    readonly object sync = new();
    readonly object readLock = new(); // DataReceived가 스레드풀에서 동시에 돌 수 있어 Read~Invoke 순서 보장. sync와 분리해 Detach와 데드락 방지
    SerialPort? port;
    int generation; // Open·Close마다 증가. 여는 중에 Close가 오면 다 열린 포트를 바로 닫음

    public event Action<byte[]>? BytesReceived;
    public event Action<string>? Disconnected;

    // Modbus RTU 장비는 장치 XML의 parity·stop을 넘김 (규격 기본은 Even). 보드 UART는 8N1
    public SerialTransport(string portName, int baudRate, Parity parity = Parity.None, StopBits stopBits = StopBits.One, int dataBits = 8)
    {
        if (dataBits != 7 && dataBits != 8)
            throw new ArgumentOutOfRangeException(nameof(dataBits), "data bits는 7 또는 8이어야 합니다.");
        this.portName = portName;
        this.baudRate = baudRate;
        this.dataBits = dataBits;
        this.parity = parity;
        this.stopBits = stopBits;
    }

    public static string[] PortNames() => SerialPort.GetPortNames();

    public bool IsOpen
    {
        get
        {
            lock (sync)
                return port is { IsOpen: true };
        }
    }

    public async Task OpenAsync(CancellationToken ct)
    {
        await CloseAsync().ConfigureAwait(false);
        int gen;
        lock (sync)
            gen = ++generation;
        var p = new SerialPort(portName, baudRate, parity, dataBits, stopBits) { WriteTimeout = WriteTimeoutMs };
        p.DataReceived += (sender, e) => OnData(p);
        try
        {
            await Task.Run(() => p.Open(), ct).ConfigureAwait(false); // BT 장치가 꺼져 있으면 수 초 멈춤 (E2)
            GC.SuppressFinalize(p.BaseStream); // USB 분리 후 finalizer 예외로 프로세스가 죽는 알려진 문제 회피 (Shutdown이 직접 정리)
        }
        catch
        {
            p.Dispose();
            throw;
        }
        lock (sync)
        {
            if (generation == gen)
            {
                port = p;
                return;
            }
        }
        // 여는 동안(BT는 수 초) Close됨: 열린 포트가 남지 않게 닫고 취소로 끝냄
        await Task.Run(() => Shutdown(p)).ConfigureAwait(false);
        throw new OperationCanceledException($"{portName}: 여는 중 닫힘");
    }

    // 호출 스레드(UI)에서 Dispose하면 DataReceived 처리 중일 때 데드락 가능 → 백그라운드
    public async Task CloseAsync()
    {
        lock (sync)
            generation++;
        if (Detach(null) is { } p)
            await Task.Run(() => Shutdown(p)).ConfigureAwait(false);
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        SerialPort? p;
        lock (sync)
            p = port;
        if (p is null)
            return;
        try
        {
            p.Write(data.ToArray(), 0, data.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException or TimeoutException)
        {
            Drop(p, e.Message);
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    void OnData(SerialPort p)
    {
        lock (readLock)
        {
            byte[] buf;
            try
            {
                int n = p.BytesToRead;
                if (n == 0)
                    return;
                buf = new byte[n];
                n = p.Read(buf, 0, n);
                if (n != buf.Length)
                    buf = buf[..n];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
            {
                Drop(p, e.Message);
                return;
            }
            lock (sync)
                if (port != p)
                    return; // 이미 닫힌(또는 다시 연) 포트의 남은 바이트
            BytesReceived?.Invoke(buf); // 구독자 예외를 포트 오류로 오인하지 않도록 try 밖
        }
    }

    // USB 분리 등. 이미 닫혔거나 다시 열린 포트면 무시.
    void Drop(SerialPort p, string reason)
    {
        if (Detach(p) is null)
            return;
        Task.Run(() => Shutdown(p)); // DataReceived 스레드에서 Close 하면 데드락
        Disconnected?.Invoke(reason);
    }

    SerialPort? Detach(SerialPort? only)
    {
        lock (sync)
        {
            if (port is null || (only is not null && port != only))
                return null;
            var p = port;
            port = null;
            return p;
        }
    }

    static void Shutdown(SerialPort p)
    {
        try
        {
            if (p.IsOpen)
                p.BaseStream.Dispose(); // SuppressFinalize 했으므로 직접
            p.Dispose(); // 분리된 포트에서 던질 수 있어 삼킴
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }
}
