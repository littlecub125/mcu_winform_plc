using Hmi.Hw.Device.Modbus;

namespace Hmi.Ap.Plc;

// IF-03·04 주소와 값의 의미 (docs/io.md 3~7절이 원본). 주소는 PDU 오프셋 (40101 = Holding 100)
public static class PlcMap
{
    // 폴링 블록
    public const ushort StatusStart = 100, StatusCount = 34; // Input 100~133
    public const ushort HmiStart = 100, HmiCount = 18;       // Holding 100~117

    // Holding (HMI → PLC)
    public const ushort CmdCode = 100, CmdParam = 101, CmdSeq = 102, Heartbeat = 103,
        TagLot = 104, TagSeq = 105, StmStatus = 106, StepLimit1 = 110;

    // Input (PLC → HMI)
    public const ushort AckSeq = 100, CmdResult = 101, RejectReason = 102, State = 110, Alarm = 111,
        PassCnt = 112, FailCnt = 113, Warn = 114, WarnCnt = 115, Rack1 = 120,
        SensorBits = 130, ActuatorBits = 131, CraneTarget = 132, RackState = 133;

    public const int RackCount = 6;

    public static readonly string[] Sensors =
        ["도착", "높이 하", "높이 상", "배출 확인", "크레인 인계", "Moving X", "Moving Z", "포크 L", "포크 M", "포크 R", "출하"];

    public static readonly string[] Actuators =
        ["투입기", "입고 컨베이어", "불량 배출기", "포크 L", "포크 R", "포크 Lift", "출고 컨베이어", "Remover 불량", "Remover 출하"];

    public static string StateName(int s) => s switch
    {
        0 => "대기", 10 => "이송", 20 => "식별", 30 => "판정", 40 => "적재", 50 => "배출",
        100 => "요청 확인", 110 => "이동", 120 => "인출", 130 => "출하",
        800 => "정지", 900 => "비상정지", 910 => "원점복귀",
        _ => $"알 수 없음 ({s})",
    };

    public static bool IsRunning(int s) => s is >= 10 and <= 50 or >= 100 and <= 130;

    // 단계 시간 제한 기본값(초). config.json·40111~ 도입 전까지 표시용
    public static int? StageLimitSec(int s) => s switch
    {
        10 => 10, 20 => 30, 30 => 3, 40 => 30, 50 => 10, 110 => 20, 120 => 10, 130 => 20, _ => null,
    };

    public static (string Text, string Action) AlarmInfo(int code) => code switch
    {
        1 => ("도착 시간 초과", "투입기·컨베이어·도착 센서 확인"),
        2 => ("태그 대기 시간 초과", "태그를 다시 대거나 상자 제거"),
        4 => ("판정 이상", "높이 센서 확인"),
        5 => ("적재 시간 초과", "크레인·포크 위치 확인 후 랙 상태 확인"),
        6 => ("배출 시간 초과", "불량 라인·배출 센서 확인"),
        7 => ("STM32 통신 끊김", "USB·UART 연결 확인"),
        11 => ("출고 이동 시간 초과", "크레인 확인"),
        12 => ("인출 시간 초과", "포크 확인"),
        13 => ("출하 시간 초과", "출하 센서 확인"),
        14 => ("Factory I/O 통신 끊김", "Factory I/O 실행·드라이버 확인"),
        15 => ("HMI 통신 끊김", "WinForms 재접속 확인"),
        _ => ($"알 수 없는 알람 ({code})", "PLC 확인"),
    };

    public static string WarnText(int w) => w switch
    {
        1 => "시작 거부",
        2 => "출고 거부",
        _ => $"알 수 없는 경고 ({w})",
    };

    public static string ResultText(int r) => r switch
    {
        0 => "수락", 1 => "거부", 2 => "완료", 3 => "실패", _ => $"알 수 없음 ({r})",
    };

    public static string RejectText(int r) => r switch
    {
        0 => "",
        1 => "운전 중", 2 => "알람 중", 3 => "재고 없음", 4 => "만재", 5 => "센서 ON", 6 => "알 수 없는 명령",
        _ => $"사유 {r}",
    };

    public static string RackStateText(int s) => s switch
    {
        0 => "빈 칸", 1 => "예약", 2 => "점유", 3 => "확인 필요", _ => "?",
    };

    // 관례 5자리 표기 (Coil 00001, Discrete 10001, Input 30001, Holding 40001)
    public static string Label(ModbusArea area, ushort addr) => area switch
    {
        ModbusArea.Coil => $"{addr + 1:00000}",
        ModbusArea.Discrete => $"{10001 + addr}",
        ModbusArea.Input => $"{30001 + addr}",
        _ => $"{40001 + addr}",
    };

    // 통신 탭 감시 표. Meaning은 값 → 설명 (없으면 빈칸)
    public sealed record Point(ModbusArea Area, ushort Addr, string Name, Func<ushort, string>? Meaning = null);

    public static readonly IReadOnlyList<Point> Points = BuildPoints();

    static List<Point> BuildPoints()
    {
        var p = new List<Point>
        {
            new(ModbusArea.Input, AckSeq, "AckSeq"),
            new(ModbusArea.Input, CmdResult, "CmdResult", v => ResultText(v)),
            new(ModbusArea.Input, RejectReason, "RejectReason", v => RejectText(v)),
            new(ModbusArea.Input, State, "State", v => $"S{v} {StateName(v)}"),
            new(ModbusArea.Input, Alarm, "Alarm", v => v == 0 ? "없음" : $"A{v:00} {AlarmInfo(v).Text}"),
            new(ModbusArea.Input, PassCnt, "PassCnt"),
            new(ModbusArea.Input, FailCnt, "FailCnt"),
            new(ModbusArea.Input, Warn, "Warn", v => v == 0 ? "없음" : $"W{v:00} {WarnText(v)}"),
            new(ModbusArea.Input, WarnCnt, "WarnCnt"),
        };
        for (int i = 0; i < RackCount; i++)
            p.Add(new(ModbusArea.Input, (ushort)(Rack1 + i), $"Rack[{i + 1}]", v => v == 0 ? "빈 칸" : $"로트 {v}"));
        p.Add(new(ModbusArea.Input, SensorBits, "SensorBits", v => Bits(v, Sensors)));
        p.Add(new(ModbusArea.Input, ActuatorBits, "ActuatorBits", v => Bits(v, Actuators)));
        p.Add(new(ModbusArea.Input, CraneTarget, "CraneTarget", v => v == 0 ? "휴지 위치" : $"위치 {v}"));
        p.Add(new(ModbusArea.Input, RackState, "RackState",
            v => string.Join(" ", Enumerable.Range(0, RackCount).Select(i => $"{i + 1}:{RackStateText((v >> (2 * i)) & 3)}"))));

        p.Add(new(ModbusArea.Holding, CmdCode, "CmdCode", v => v == 0 ? "" : ((PlcCommand)v).ToString()));
        p.Add(new(ModbusArea.Holding, CmdParam, "CmdParam"));
        p.Add(new(ModbusArea.Holding, CmdSeq, "CmdSeq"));
        p.Add(new(ModbusArea.Holding, Heartbeat, "Heartbeat"));
        p.Add(new(ModbusArea.Holding, TagLot, "TagLot", v => v == 0 ? "미등록" : $"로트 {v}"));
        p.Add(new(ModbusArea.Holding, TagSeq, "TagSeq"));
        p.Add(new(ModbusArea.Holding, StmStatus, "StmStatus", v => v == 0 ? "정상" : "무응답"));
        string[] stages = ["S10", "S20", "S30", "S40", "S50", "S110", "S120", "S130"];
        for (int i = 0; i < stages.Length; i++)
        {
            string st = stages[i];
            p.Add(new(ModbusArea.Holding, (ushort)(StepLimit1 + i), $"StepLimit[{i + 1}]", v => v == 0 ? $"{st} 기본값" : $"{st} {v}초"));
        }
        return p;
    }

    public static string Bits(ushort v, string[] names)
    {
        var on = Enumerable.Range(0, names.Length).Where(i => (v >> i & 1) != 0).Select(i => names[i]).ToList();
        return on.Count == 0 ? "없음" : string.Join(", ", on);
    }
}

// IF-03 명령 코드 (4·5는 후속)
public enum PlcCommand : ushort { Start = 1, Stop = 2, Reset = 3, Unload = 6, Home = 7, EStop = 8 }

public static class PlcCommandText
{
    public static string Name(PlcCommand c) => c switch
    {
        PlcCommand.Start => "시작",
        PlcCommand.Stop => "정지",
        PlcCommand.Reset => "리셋",
        PlcCommand.Unload => "출고",
        PlcCommand.Home => "원점복귀",
        PlcCommand.EStop => "즉시 정지",
        _ => c.ToString(),
    };
}
