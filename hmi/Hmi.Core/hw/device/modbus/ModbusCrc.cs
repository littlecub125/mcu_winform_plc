namespace Hmi.Hw.Device.Modbus;

public static class ModbusCrc
{
    // CRC-16/MODBUS: poly 0xA001(반사), init 0xFFFF. 프레임에는 하위 바이트 먼저
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }
}
