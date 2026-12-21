namespace Hmi.Ap.Presenter;

public enum PlcState { Disconnected, Connecting, Connected }

// PLC 통신 첫 화면 (Passive View). 이벤트는 UI 스레드에서 올림, Show*는 Presenter가 Post 안에서만 부름.
public interface IPlcView : IView
{
    event Action<string, int>? ConnectRequested;      // host, port (검증된 값)
    event Action? DisconnectRequested;
    event Action<ushort, ushort>? WriteRequested;     // addr, value (검증된 값)
    event Action? Closing;

    void ShowState(PlcState state, string text);
    void ShowRegisters(ushort inputStart, ushort[] input, ushort holdingStart, ushort[] holding);
    void ShowError(string text);
}
