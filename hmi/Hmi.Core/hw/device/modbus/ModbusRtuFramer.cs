namespace Hmi.Hw.Device.Modbus;

// RTU: 주소(1) | PDU | CRC16(2, 하위 먼저). 응답 끝은 기능코드별 예상 길이로 판단.
public sealed class ModbusRtuFramer : IModbusFramer
{
    readonly byte slave;
    readonly List<byte> buf = new();

    public int MismatchCount { get; private set; }
    public TimeSpan InterFrameGap { get; }

    public ModbusRtuFramer(byte slave, int baud)
    {
        this.slave = slave;
        // 3.5문자 × 11비트. 19200 baud 넘으면 규격대로 1.75ms 고정
        double ms = baud > 19200 ? 1.75 : 3.5 * 11 * 1000.0 / baud;
        InterFrameGap = TimeSpan.FromMilliseconds(Math.Ceiling(ms));
    }

    public byte[] Encode(ReadOnlySpan<byte> pdu)
    {
        buf.Clear();
        var frame = new byte[pdu.Length + 3];
        frame[0] = slave;
        pdu.CopyTo(frame.AsSpan(1));
        ushort crc = ModbusCrc.Compute(frame.AsSpan(0, pdu.Length + 1));
        frame[^2] = (byte)crc;
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }

    public byte[]? Push(ReadOnlySpan<byte> data, int expectedPduLength)
    {
        buf.AddRange(data);
        bool dropped = false;
        try
        {
            while (buf.Count >= 2)
            {
                if (buf[0] != slave)
                {
                    buf.RemoveAt(0);
                    dropped = true;
                    continue;
                }
                int total = (buf[1] & ModbusPdu.ExceptionFlag) != 0 ? 5 : 1 + expectedPduLength + 2;
                if (buf.Count < total)
                    return null;

                var frame = buf.GetRange(0, total).ToArray();
                ushort crc = (ushort)(frame[^2] | (frame[^1] << 8));
                if (ModbusCrc.Compute(frame.AsSpan(0, total - 2)) != crc)
                {
                    buf.RemoveAt(0);
                    dropped = true;
                    continue;
                }
                buf.RemoveRange(0, total);
                return frame[1..^2];
            }
            return null;
        }
        finally
        {
            if (dropped)
                MismatchCount++;
        }
    }

    public void Reset() => buf.Clear();
}
