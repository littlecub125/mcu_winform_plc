namespace Hmi.Hw.Driver;

// 바이트 송수신만. 프로토콜(Dxl·Modbus)은 위에서 이 인터페이스만 쓴다.
public interface ITransport : IAsyncDisposable
{
    Task OpenAsync(CancellationToken ct);
    Task CloseAsync();                       // 의도한 해제는 Disconnected를 내지 않음
    bool IsOpen { get; }
    void Write(ReadOnlySpan<byte> data);     // 실패 시 예외 대신 Disconnected
    event Action<byte[]>? BytesReceived;     // 백그라운드 스레드
    event Action<string>? Disconnected;      // 사유, 백그라운드 스레드
}
