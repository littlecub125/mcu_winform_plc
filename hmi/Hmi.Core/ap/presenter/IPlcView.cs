using Hmi.Ap.Plc;
using Hmi.Hw.Device.Modbus;

namespace Hmi.Ap.Presenter;

public enum PlcState { Disconnected, Connecting, Connected }

// PLC 운전 화면 (Passive View). 이벤트는 UI 스레드에서 올림, Show*는 Presenter가 Post 안에서만 부름.
public interface IPlcView : IView
{
    event Action<string, int>? ConnectRequested;      // host, port (검증된 값)
    event Action? DisconnectRequested;
    event Action<ushort, ushort>? WriteRequested;     // addr, value (검증된 값)
    event Action<PlcCommand, ushort>? CommandRequested; // 명령, 파라미터 (출고 로트)
    event Action<ModbusArea, ushort, ushort>? ReadRequested; // 영역, 시작, 개수 (검증된 값)
    event Action? AlarmAckRequested;                  // 활성 알람 확인 (HMI 기록만)
    event Action? Closing;

    void ShowState(PlcState state, string text);
    void ShowRegisters(ushort inputStart, ushort[] input, ushort holdingStart, ushort[] holding);
    void ShowStatus(PlcStatus status, TimeSpan inState); // inState: 현재 단계에 머문 시간 (HMI 관측)
    void ShowCommand(string text, bool busy);            // busy: 응답 대기 중
    void ShowAlarms(IReadOnlyList<AlarmEntry> entries);  // 최신이 앞
    void ShowRead(ModbusArea area, ushort start, ushort[] values);
    void ShowError(string text);
}
