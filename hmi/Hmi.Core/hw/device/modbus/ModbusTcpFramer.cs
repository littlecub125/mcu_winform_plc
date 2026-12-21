namespace Hmi.Hw.Device.Modbus;

// TCP: MBAP[트랜잭션ID(2) | 프로토콜ID(2)=0 | 길이(2) | 유닛ID(1)] | PDU (빅 엔디언).
// 응답은 트랜잭션 ID·유닛 ID로 요청과 대조, 다르면 버림 (E28).
public sealed class ModbusTcpFramer : IModbusFramer
{
    const int MbapSize = 7;
    const int MaxLength = 254; // 유닛(1) + PDU 최대 253

    readonly byte unit;
    readonly List<byte> buf = new();
    ushort tid;

    public int MismatchCount { get; private set; }
    public TimeSpan InterFrameGap => TimeSpan.Zero;

    public ModbusTcpFramer(byte unit)
    {
        this.unit = unit;
    }

    public byte[] Encode(ReadOnlySpan<byte> pdu)
    {
        buf.Clear(); // 이전 교환의 남은 조각이 MBAP 경계를 어긋나게 하지 않게
        tid++;
        int len = pdu.Length + 1;
        byte[] header = new byte[]
        {
            (byte)(tid >> 8),
            (byte)tid,
            0,
            0,
            (byte)(len >> 8),
            (byte)len,
            unit,
        };
        return header.Concat(pdu.ToArray()).ToArray();
    }

    public byte[]? Push(ReadOnlySpan<byte> data, int expectedPduLength)
    {
        buf.AddRange(data);
        while (buf.Count >= MbapSize)
        {
            int len = (buf[4] << 8) | buf[5];
            if (len < 2 || len > MaxLength)
            {
                MismatchCount++;
                buf.Clear(); // 스트림 경계를 잃음
                return null;
            }
            int total = 6 + len;
            if (buf.Count < total)
                return null;

            var frame = buf.GetRange(0, total).ToArray();
            buf.RemoveRange(0, total);
            ushort rtid = (ushort)((frame[0] << 8) | frame[1]);
            bool protocolOk = frame[2] == 0 && frame[3] == 0;
            if (rtid != tid || !protocolOk || frame[6] != unit)
            {
                MismatchCount++;
                continue;
            }
            return frame[MbapSize..];
        }
        return null;
    }

    public void Reset() => buf.Clear();
}
