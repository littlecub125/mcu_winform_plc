namespace Hmi.Ap.Plc;

// Input 100~133 한 번 읽은 값 (IF-04). 화면은 이것만 받음
public sealed record PlcStatus(
    ushort AckSeq, ushort CmdResult, ushort RejectReason,
    ushort State, ushort Alarm, ushort PassCnt, ushort FailCnt, ushort Warn, ushort WarnCnt,
    ushort[] Racks, ushort SensorBits, ushort ActuatorBits, ushort CraneTarget, ushort RackState)
{
    // 읽은 블록이 100~133을 다 덮지 않으면 null
    public static PlcStatus? From(ushort start, ushort[] regs)
    {
        if (start > PlcMap.StatusStart || start + regs.Length < PlcMap.StatusStart + PlcMap.StatusCount)
            return null;
        ushort R(int addr) => regs[addr - start];
        var racks = new ushort[PlcMap.RackCount];
        for (int i = 0; i < racks.Length; i++)
            racks[i] = R(PlcMap.Rack1 + i);
        return new(R(PlcMap.AckSeq), R(PlcMap.CmdResult), R(PlcMap.RejectReason),
            R(PlcMap.State), R(PlcMap.Alarm), R(PlcMap.PassCnt), R(PlcMap.FailCnt), R(PlcMap.Warn), R(PlcMap.WarnCnt),
            racks, R(PlcMap.SensorBits), R(PlcMap.ActuatorBits), R(PlcMap.CraneTarget), R(PlcMap.RackState));
    }

    // rack 1~6 → 0 빈 칸 / 1 예약 / 2 점유 / 3 확인 필요
    public int RackStateOf(int rack) => (RackState >> (2 * (rack - 1))) & 3;

    public bool Sensor(int bit) => (SensorBits >> bit & 1) != 0;
    public bool Actuator(int bit) => (ActuatorBits >> bit & 1) != 0;
}
