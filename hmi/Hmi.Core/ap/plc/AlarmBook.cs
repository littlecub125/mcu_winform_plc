namespace Hmi.Ap.Plc;

public enum AlarmLevel { Stop, Warn }

// 알람 한 건. 확인(Acked)은 HMI만 기록 (설비 동작 없음), 해제(Cleared)는 PLC 코드가 0이 된 시각
public sealed record AlarmEntry(
    long Id, DateTime Raised, AlarmLevel Level, string Code, string Text, string Action, string Stage,
    DateTime? Acked = null, DateTime? Cleared = null)
{
    public bool Active => Cleared is null;
}

// PLC 상태 스냅샷을 받아 알람 발생·해제·경고를 기록. 스레드 안전 (폴링·UI 양쪽에서 부름)
public sealed class AlarmBook(int capacity = 500)
{
    readonly object sync = new();
    readonly List<AlarmEntry> entries = new(); // 최신이 앞
    long nextId = 1;
    ushort alarm;
    ushort? warnCnt;  // null = 첫 샘플 전 (접속 직후 카운터는 새 경고 아님)

    // 바뀌었으면 true
    public bool Update(PlcStatus s, DateTime now)
    {
        lock (sync)
        {
            bool changed = false;
            if (s.Alarm != alarm)
            {
                for (int i = 0; i < entries.Count; i++)
                    if (entries[i] is { Active: true, Level: AlarmLevel.Stop } e)
                        entries[i] = e with { Cleared = now };
                if (s.Alarm != 0)
                {
                    var (text, action) = PlcMap.AlarmInfo(s.Alarm);
                    Add(new(nextId++, now, AlarmLevel.Stop, $"A{s.Alarm:00}", text, action, PlcMap.StateName(s.State)));
                }
                alarm = s.Alarm;
                changed = true;
            }
            if (warnCnt is { } prev && s.WarnCnt != prev && s.Warn != 0)
            {
                // 경고는 진행을 막지 않음: 발생 즉시 해제로 기록
                Add(new(nextId++, now, AlarmLevel.Warn, $"W{s.Warn:00}",
                    $"{PlcMap.WarnText(s.Warn)}: {PlcMap.RejectText(s.RejectReason)}", "사유 확인 후 다시 명령",
                    PlcMap.StateName(s.State), Cleared: now));
                changed = true;
            }
            warnCnt = s.WarnCnt;
            return changed;
        }
    }

    // 확인 안 된 활성 정지 알람을 모두 확인
    public bool Ack(DateTime now)
    {
        lock (sync)
        {
            bool changed = false;
            for (int i = 0; i < entries.Count; i++)
                if (entries[i] is { Acked: null, Level: AlarmLevel.Stop } e)
                {
                    entries[i] = e with { Acked = now };
                    changed = true;
                }
            return changed;
        }
    }

    // 연결이 바뀌면 다음 샘플을 첫 샘플로 (접속 직후 경고 카운터 무시)
    public void ResetSampling()
    {
        lock (sync)
            warnCnt = null;
    }

    public IReadOnlyList<AlarmEntry> Snapshot()
    {
        lock (sync)
            return entries.ToArray();
    }

    void Add(AlarmEntry e)
    {
        entries.Insert(0, e);
        if (entries.Count > capacity)
            entries.RemoveAt(entries.Count - 1);
    }
}
