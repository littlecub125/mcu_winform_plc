using System.Net;
using System.Net.Sockets;
using Hmi.Hw.Driver;
using Xunit;

namespace Hmi.Tests;

// 로컬 TcpListener로 실제 소켓 왕복
public sealed class TcpTransportTests : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly int port;

    public TcpTransportTests()
    {
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Dispose() => listener.Stop();

    static async Task<byte[]> ReadExactly(NetworkStream s, int n)
    {
        var buf = new byte[n];
        await s.ReadExactlyAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        return buf;
    }

    [Fact]
    public async Task Open_Write_Receive_RoundTrip()
    {
        await using var t = new TcpTransport("127.0.0.1", port);
        var received = new TaskCompletionSource<byte[]>();
        t.BytesReceived += data => received.TrySetResult(data);

        var accept = listener.AcceptTcpClientAsync();
        await t.OpenAsync(CancellationToken.None);
        using var server = await accept;
        var s = server.GetStream();

        t.Write([1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, await ReadExactly(s, 3));

        await s.WriteAsync(new byte[] { 9, 8 });
        Assert.Equal(new byte[] { 9, 8 }, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(t.IsOpen);
    }

    [Fact]
    public async Task RemoteClose_RaisesDisconnected()
    {
        await using var t = new TcpTransport("127.0.0.1", port);
        var disconnected = new TaskCompletionSource<string>();
        t.Disconnected += reason => disconnected.TrySetResult(reason);

        var accept = listener.AcceptTcpClientAsync();
        await t.OpenAsync(CancellationToken.None);
        (await accept).Dispose();

        Assert.Equal("원격 종료", await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(t.IsOpen);
    }

    [Fact]
    public async Task Close_NoDisconnectedEvent()
    {
        await using var t = new TcpTransport("127.0.0.1", port);
        var raised = false;
        t.Disconnected += reason => raised = true;

        var accept = listener.AcceptTcpClientAsync();
        await t.OpenAsync(CancellationToken.None);
        using var server = await accept;
        await t.CloseAsync();
        await Task.Delay(50); // 읽기 루프 종료 대기

        Assert.False(t.IsOpen);
        Assert.False(raised);
    }

    [Fact]
    public async Task Open_Refused_Throws()
    {
        listener.Stop();
        await using var t = new TcpTransport("127.0.0.1", port);
        await Assert.ThrowsAsync<SocketException>(() => t.OpenAsync(CancellationToken.None));
        Assert.False(t.IsOpen);
    }

    [Fact]
    public async Task Write_WhenClosed_Ignored()
    {
        await using var t = new TcpTransport("127.0.0.1", port);
        t.Write([1]);
        Assert.False(t.IsOpen);
    }
}
