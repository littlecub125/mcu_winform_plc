using Hmi.Ap.Plc;
using Hmi.Ap.Presenter;
using Hmi.Hw.Device.Modbus;
using Hmi.Tests.Fakes;

namespace Hmi.Tests;

// WBS 4.1 IF-03·04: 상태 해석, 알람 기록, Heartbeat, 명령 SeqNo/Ack, 직접 읽기
public class PlcLinkTests : IDisposable
{
    readonly FakePlcView view = new();
    readonly FakeModbusSlave slave = new(tcp: true);

    public PlcLinkTests()
    {
        slave.Define(ModbusArea.Input, PlcMap.StatusStart, PlcMap.StatusCount);
        slave.Define(ModbusArea.Holding, PlcMap.HmiStart, PlcMap.HmiCount, rw: true);
        _ = new PlcPresenter(view, (_, _) => slave, 1, PlcMap.StatusStart, PlcMap.StatusCount, PlcMap.HmiStart, PlcMap.HmiCount,
            TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), 1, 3, hmiLink: true);
    }

    public void Dispose()
    {
        try
        {
            view.Close();
            Thread.Sleep(20);
            Assert.Equal(0, view.Violations);
        }
        finally
        {
            view.Dispose();
        }
    }

    static PlcStatus? LastStatus(List<FakePlcView.Call> c) => c.LastOrDefault(x => x.Kind == "Status")?.Data as PlcStatus;
    static IReadOnlyList<AlarmEntry> LastAlarms(List<FakePlcView.Call> c) =>
        c.LastOrDefault(x => x.Kind == "Alarms")?.Data as IReadOnlyList<AlarmEntry> ?? [];

    void Connect()
    {
        view.Connect();
        view.WaitFor(c => LastStatus(c) is not null, 1000, "첫 ShowStatus");
    }

    [Fact]
    public void L1_Status_DecodedFromInputBlock()
    {
        slave.Set(ModbusArea.Input, PlcMap.State, 20, 2, 14, 6);        // State, Alarm, Pass, Fail
        slave.Set(ModbusArea.Input, PlcMap.Rack1, 3, 0, 5, 0, 0, 0);
        slave.Set(ModbusArea.Input, PlcMap.RackState, 0b11_10);           // 랙1 점유(2), 랙2 확인 필요(3)
        Connect();
        var s = LastStatus(view.Calls)!;
        Assert.Equal((20, 2, 14, 6), (s.State, s.Alarm, s.PassCnt, s.FailCnt));
        Assert.Equal([3, 0, 5, 0, 0, 0], s.Racks);
        Assert.Equal(2, s.RackStateOf(1));
        Assert.Equal(3, s.RackStateOf(2));
        Assert.Equal(0, s.RackStateOf(3));
    }

    [Fact]
    public void L2_From_RejectsBlockThatDoesNotCover()
    {
        Assert.Null(PlcStatus.From(100, new ushort[10]));
        Assert.NotNull(PlcStatus.From(90, new ushort[44]));
    }

    [Fact]
    public void L3_Heartbeat_WrittenEveryPoll()
    {
        Connect();
        ushort first = slave.Get(ModbusArea.Holding, PlcMap.Heartbeat)[0];
        view.WaitFor(_ => slave.Get(ModbusArea.Holding, PlcMap.Heartbeat)[0] - first >= 3, 1000, "Heartbeat 3회 증가");
    }

    [Fact]
    public void L4_Command_WritesCodeParamSeq_AndAckCompletes()
    {
        Connect();
        view.Command(PlcCommand.Unload, 7);
        view.WaitFor(_ => slave.Get(ModbusArea.Holding, PlcMap.CmdCode)[0] == 6, 1000, "CmdCode 6");
        var w = slave.Get(ModbusArea.Holding, PlcMap.CmdCode, 3);
        Assert.Equal(7, w[1]);
        Assert.NotEqual(0, w[2]);
        Assert.Contains(view.Calls, c => c.Kind == "CmdBusy");

        slave.Set(ModbusArea.Input, PlcMap.AckSeq, w[2], 1, 3);           // 거부, 재고 없음
        view.WaitFor(c => c.Any(x => x.Kind == "CmdDone" && x.Text == "출고 거부: 재고 없음"), 1000, "Ack 거부 표시");
    }

    [Fact]
    public void L5_Command_NoAck_TimesOutH03()
    {
        Connect();
        view.Command(PlcCommand.Start);
        view.WaitFor(c => c.Any(x => x.Kind == "CmdDone" && x.Text.Contains("응답 없음")), 3000, "H03");
    }

    [Fact]
    public void L6_PendingCommand_BlocksOthers_ButStopOverrides()
    {
        Connect();
        view.Command(PlcCommand.Start);
        view.WaitFor(_ => slave.Get(ModbusArea.Holding, PlcMap.CmdCode)[0] == 1, 1000, "시작 전송");
        ushort seq1 = slave.Get(ModbusArea.Holding, PlcMap.CmdSeq)[0];

        view.Command(PlcCommand.Home);
        view.WaitFor(c => c.Any(x => x.Kind == "CmdBusy" && x.Text.Contains("응답 대기 중")), 1000, "다른 명령 막힘");
        Assert.Equal(1, slave.Get(ModbusArea.Holding, PlcMap.CmdCode)[0]);

        view.Command(PlcCommand.Stop);
        view.WaitFor(_ => slave.Get(ModbusArea.Holding, PlcMap.CmdCode)[0] == 2, 1000, "정지는 바로 전송");
        ushort seq2 = slave.Get(ModbusArea.Holding, PlcMap.CmdSeq)[0];
        Assert.NotEqual(seq1, seq2);
        Assert.NotEqual(0, seq2);
    }

    [Fact]
    public void L7_Alarm_RaisedAckedCleared()
    {
        Connect();
        slave.Set(ModbusArea.Input, PlcMap.Alarm, 2);
        view.WaitFor(c => LastAlarms(c) is [{ Code: "A02", Active: true, Acked: null }], 1000, "A02 발생");
        view.AckAlarms();
        view.WaitFor(c => LastAlarms(c) is [{ Acked: not null }], 1000, "확인 기록");
        slave.Set(ModbusArea.Input, PlcMap.Alarm, 0);
        view.WaitFor(c => LastAlarms(c) is [{ Active: false }], 1000, "해제 기록");
    }

    [Fact]
    public void L8_DirectRead_CoilsAsZeroOne()
    {
        slave.Define(ModbusArea.Coil, 0, 3);
        slave.Set(ModbusArea.Coil, 0, 1, 0, 1);
        Connect();
        view.Read(ModbusArea.Coil, 0, 3);
        view.WaitFor(c => c.Any(x => x.Kind == "Read" && x.Input.SequenceEqual(new ushort[] { 1, 0, 1 })), 1000, "Coil 직접 읽기");
    }
}

public class AlarmBookTests
{
    static PlcStatus S(ushort alarm = 0, ushort warn = 0, ushort warnCnt = 0, ushort reason = 0) =>
        new(0, 0, reason, 0, alarm, 0, 0, warn, warnCnt, new ushort[6], 0, 0, 0, 0);

    [Fact]
    public void WarnCounter_AtConnect_IsNotNewWarning()
    {
        var book = new AlarmBook();
        Assert.False(book.Update(S(warn: 1, warnCnt: 5), DateTime.Now));
        Assert.True(book.Update(S(warn: 1, warnCnt: 6, reason: 5), DateTime.Now));
        var w = Assert.Single(book.Snapshot());
        Assert.Equal(("W01", AlarmLevel.Warn, "시작 거부: 센서 ON"), (w.Code, w.Level, w.Text));
        Assert.False(w.Active);
    }

    [Fact]
    public void AlarmChange_ClearsPrevious_AndRaisesNew()
    {
        var book = new AlarmBook();
        book.Update(S(alarm: 1), DateTime.Now);
        book.Update(S(alarm: 5), DateTime.Now);
        var e = book.Snapshot();
        Assert.Equal(["A05", "A01"], e.Select(x => x.Code));
        Assert.True(e[0].Active);
        Assert.False(e[1].Active);
    }

    [Fact]
    public void Capacity_DropsOldest()
    {
        var book = new AlarmBook(capacity: 2);
        for (ushort a = 1; a <= 3; a++)
            book.Update(S(alarm: a), DateTime.Now);
        Assert.Equal(["A03", "A02"], book.Snapshot().Select(x => x.Code));
    }
}
