namespace Hmi.Hw.Device.Modbus;

// PDU = 기능코드(1) | 데이터. 레지스터는 빅 엔디언 (modbus.md).
public static class ModbusPdu
{
    public const byte ReadCoils = 0x01;
    public const byte ReadDiscreteInputs = 0x02;
    public const byte ReadHoldingRegisters = 0x03;
    public const byte ReadInputRegisters = 0x04;
    public const byte WriteSingleCoil = 0x05;
    public const byte WriteSingleRegister = 0x06;
    public const byte WriteMultipleCoils = 0x0F;
    public const byte WriteMultipleRegisters = 0x10;
    public const byte ExceptionFlag = 0x80;

    public const int MaxReadBits = 2000;
    public const int MaxReadRegisters = 125;
    public const int MaxWriteBits = 1968;
    public const int MaxWriteRegisters = 123;

    public static byte[] Read(byte fc, ushort addr, ushort count)
    {
        return new byte[] { fc, Hi(addr), Lo(addr), Hi(count), Lo(count) };
    }

    public static byte[] WriteCoil(ushort addr, bool on)
    {
        byte value = on ? (byte)0xFF : (byte)0x00;
        return new byte[] { WriteSingleCoil, Hi(addr), Lo(addr), value, 0x00 };
    }

    public static byte[] WriteRegister(ushort addr, ushort value)
    {
        return new byte[] { WriteSingleRegister, Hi(addr), Lo(addr), Hi(value), Lo(value) };
    }

    public static byte[] WriteCoils(ushort addr, IReadOnlyList<bool> values)
    {
        var bits = PackBits(values);
        byte[] header = new byte[]
        {
            WriteMultipleCoils,
            Hi(addr),
            Lo(addr),
            Hi((ushort)values.Count),
            Lo((ushort)values.Count),
            (byte)bits.Length,
        };
        return header.Concat(bits).ToArray();
    }

    public static byte[] WriteRegisters(ushort addr, IReadOnlyList<ushort> values)
    {
        var data = new byte[values.Count * 2];
        for (int i = 0; i < values.Count; i++)
        {
            data[2 * i] = Hi(values[i]);
            data[2 * i + 1] = Lo(values[i]);
        }
        byte[] header = new byte[]
        {
            WriteMultipleRegisters,
            Hi(addr),
            Lo(addr),
            Hi((ushort)values.Count),
            Lo((ushort)values.Count),
            (byte)data.Length,
        };
        return header.Concat(data).ToArray();
    }

    // 정상 응답 PDU 길이 (기능코드 포함). RTU는 3.5문자 무음 대신 이 길이로 응답 끝 판단
    public static int ResponseLength(ReadOnlySpan<byte> request)
    {
        switch (request[0])
        {
            case ReadCoils:
            case ReadDiscreteInputs:
                return 2 + (U16(request, 3) + 7) / 8;
            case ReadHoldingRegisters:
            case ReadInputRegisters:
                return 2 + U16(request, 3) * 2;
            default:
                return 5; // 쓰기 4종: 주소 + 값/개수 에코
        }
    }

    // 응답이 이 요청의 것인지 (기능코드, 바이트 수, 쓰기 에코). 예외 응답도 true (E28 판단용)
    public static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response)
    {
        if (response.Length == 2 && response[0] == (request[0] | ExceptionFlag))
            return true;
        if (response.Length != ResponseLength(request) || response[0] != request[0])
            return false;
        switch (request[0])
        {
            case ReadCoils:
            case ReadDiscreteInputs:
            case ReadHoldingRegisters:
            case ReadInputRegisters:
                return response[1] == response.Length - 2;
            case WriteSingleCoil:
            case WriteSingleRegister:
                return response.SequenceEqual(request);
            default:
                return response[1..5].SequenceEqual(request[1..5]);
        }
    }

    public static bool IsException(ReadOnlySpan<byte> response) => (response[0] & ExceptionFlag) != 0;

    public static bool[] ParseBits(ReadOnlySpan<byte> response, int count)
    {
        var r = new bool[count];
        for (int i = 0; i < count; i++)
            r[i] = (response[2 + i / 8] & (1 << (i % 8))) != 0;
        return r;
    }

    public static ushort[] ParseRegisters(ReadOnlySpan<byte> response, int count)
    {
        var r = new ushort[count];
        for (int i = 0; i < count; i++)
            r[i] = U16(response, 2 + 2 * i);
        return r;
    }

    // 비트 0이 첫 바이트 LSB
    public static byte[] PackBits(IReadOnlyList<bool> values)
    {
        var b = new byte[(values.Count + 7) / 8];
        for (int i = 0; i < values.Count; i++)
            if (values[i])
                b[i / 8] |= (byte)(1 << (i % 8));
        return b;
    }

    public static string ExceptionText(int code)
    {
        switch (code)
        {
            case 1: return "Illegal Function";
            case 2: return "Illegal Data Address";
            case 3: return "Illegal Data Value";
            case 4: return "Slave Device Failure";
            case 5: return "Acknowledge";
            case 6: return "Slave Device Busy";
            case 0x0A: return "Gateway Path Unavailable";
            case 0x0B: return "Gateway Target Failed to Respond";
            default: return $"알 수 없는 예외({code})";
        }
    }

    public static ushort U16(ReadOnlySpan<byte> b, int i) => (ushort)((b[i] << 8) | b[i + 1]);

    static byte Hi(ushort v) => (byte)(v >> 8);

    static byte Lo(ushort v) => (byte)v;
}
