namespace Hmi.Hw.Device;

public enum DeviceErrorKind
{
    Timeout,
    DeviceError,   // Dxl Status ERR 1~7, Modbus 예외 코드
    Corrupt,
    Disconnected,
}

// Dynamixel·Modbus 공통 장치 오류 (exceptions.md).
public sealed class DeviceException : Exception
{
    public DeviceErrorKind Kind { get; }
    public string Device { get; }
    public int? Code { get; }

    public DeviceException(DeviceErrorKind kind, string device, int? code, string message)
        : base(message)
    {
        Kind = kind;
        Device = device;
        Code = code;
    }
}
