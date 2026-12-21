using System.Net.Sockets;

namespace Hmi.Hw.Driver;

// TCP 클라이언트. Dxl 보드(WiFi)·Modbus TCP·JSON 줄 링크가 같이 씀.
public sealed class TcpTransport : ITransport
{
    const int ConnectTimeoutMs = 3000; // E24
    const int SendTimeoutMs = 500;     // 송신 버퍼가 차도 버스 요청이 무한히 막히지 않게 (SerialTransport와 같음)

    readonly string host;
    readonly int port;
    readonly object sync = new();
    Connection? conn;

    sealed record Connection(TcpClient Client, NetworkStream Stream, CancellationTokenSource ReadCts)
    {
        public Task? ReadTask { get; set; }
    }

    public event Action<byte[]>? BytesReceived;
    public event Action<string>? Disconnected;

    public TcpTransport(string host, int port)
    {
        this.host = host;
        this.port = port;
    }

    public bool IsOpen
    {
        get
        {
            lock (sync)
                return conn is not null;
        }
    }

    public async Task OpenAsync(CancellationToken ct)
    {
        await CloseAsync().ConfigureAwait(false);
        var client = new TcpClient { NoDelay = true, SendTimeout = SendTimeoutMs };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ConnectTimeoutMs);
        try
        {
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException($"{host}:{port} 접속 시간 초과 ({ConnectTimeoutMs}ms)");
        }
        catch
        {
            client.Dispose();
            throw;
        }

        var c = new Connection(client, client.GetStream(), new CancellationTokenSource());
        Connection? old;
        lock (sync)
        {
            old = conn; // OpenAsync가 동시에 불린 경우 먼저 연 연결
            conn = c;
        }
        if (old is not null)
            Shutdown(old);
        c.ReadTask = ReadLoopAsync(c);
    }

    public Task CloseAsync()
    {
        if (Detach(null) is { } c)
            Shutdown(c);
        return Task.CompletedTask;
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        Connection? c;
        lock (sync)
            c = conn;
        if (c is null)
            return;
        try
        {
            c.Stream.Write(data);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Drop(c, e.Message);
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    async Task ReadLoopAsync(Connection c)
    {
        var buf = new byte[4096];
        while (true)
        {
            int n;
            try
            {
                n = await c.Stream.ReadAsync(buf, c.ReadCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return; // CloseAsync
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
            {
                Drop(c, e.Message);
                return;
            }
            if (n == 0)
            {
                Drop(c, "원격 종료");
                return;
            }
            try
            {
                BytesReceived?.Invoke(buf[..n]);
            }
            catch (Exception e)
            {
                // 구독자 버그로 루프가 조용히 죽어 IsOpen만 남는 것보다 끊김으로 드러냄
                Drop(c, $"수신 처리 오류: {e.Message}");
                return;
            }
        }
    }

    void Drop(Connection c, string reason)
    {
        if (Detach(c) is null)
            return;
        Shutdown(c);
        Disconnected?.Invoke(reason);
    }

    Connection? Detach(Connection? only)
    {
        lock (sync)
        {
            if (conn is null || (only is not null && conn != only))
                return null;
            var c = conn;
            conn = null;
            return c;
        }
    }

    static void Shutdown(Connection c)
    {
        c.ReadCts.Cancel();
        c.Client.Dispose();
        c.ReadCts.Dispose();
    }
}
