namespace Hmi.Hw.Device.Modbus;

// PDU ↔ 전송 프레임 (RTU: 주소 + PDU + CRC, TCP: MBAP + PDU). 마스터 쪽.
public interface IModbusFramer
{
    byte[] Encode(ReadOnlySpan<byte> pdu);
    byte[]? Push(ReadOnlySpan<byte> data, int expectedPduLength);
    void Reset();
    int MismatchCount { get; }
    TimeSpan InterFrameGap { get; }
}
