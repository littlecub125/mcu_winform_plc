using System.Threading.Channels;

namespace Hmi.Ap.Util;

public enum LogLevel { Info, Warn, Error }

// 호출 쪽은 채널에 넣기만 (수신·UI 스레드를 막지 않음). 백그라운드 writer가 묶어서 파일에 쓰고 Written으로 알림.
// 형식 `HH:mm:ss.fff [I|W|E] 메시지` (logging-settings.md). 파일은 Configure 전에는 안 씀 (테스트).
public static class Log
{
    const int BatchIntervalMs = 100; // 화면 갱신 묶음 주기

    sealed record Entry(DateTime Time, LogLevel Level, string Message, TaskCompletionSource? Flush = null);

    const int RecentMax = 500;

    static readonly Channel<Entry> channel = Channel.CreateUnbounded<Entry>(new UnboundedChannelOptions { SingleReader = true });
    static readonly Queue<string> recent = new();
    static readonly object recentSync = new();
    static volatile string? dir;

    static Log()
    {
        Task.Run(WriteLoopAsync);
    }

    // 백그라운드 스레드, 최대 100ms마다 묶음 하나
    public static event Action<IReadOnlyList<string>>? Written;

    // 최근 줄(최대 500)을 돌려주고 이후 줄은 handler로. 둘 사이 빠지거나 겹치는 줄 없음 (화면이 늦게 구독해도 시작 로그가 보이게)
    public static IReadOnlyList<string> Subscribe(Action<IReadOnlyList<string>> handler)
    {
        lock (recentSync)
        {
            Written += handler;
            return recent.ToList();
        }
    }

    // null = 파일 안 씀. Program은 첫 로그보다 먼저 호출 (그 전 줄은 파일에 안 남음)
    public static void Configure(string? logDir) => dir = logDir;

    public static void Info(string msg) => Add(LogLevel.Info, msg);
    public static void Warn(string msg) => Add(LogLevel.Warn, msg);
    public static void Error(string msg) => Add(LogLevel.Error, msg);

    public static string Format(DateTime time, LogLevel level, string msg) =>
        $"{time:HH:mm:ss.fff} [{level switch { LogLevel.Warn => 'W', LogLevel.Error => 'E', _ => 'I' }}] {msg}";

    // 지금까지 넣은 줄이 파일·Written까지 처리될 때까지 대기 (종료, 처리 안 된 예외, 테스트)
    public static Task FlushAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Writer.TryWrite(new Entry(DateTime.Now, LogLevel.Info, "", tcs));
        return tcs.Task;
    }

    // 시작 시 1회: 보관 기간 지난 yyyyMMdd.log 삭제
    public static void DeleteOlderThan(int days, DateTime now)
    {
        if (dir is not { } d || !Directory.Exists(d))
            return;
        var cutoff = now.Date.AddDays(-days);
        foreach (var f in Directory.GetFiles(d, "*.log"))
        {
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var day) && day < cutoff)
            {
                try
                {
                    File.Delete(f);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // 다음 실행 때 다시 시도
                }
            }
        }
    }

    static void Add(LogLevel level, string msg) => channel.Writer.TryWrite(new Entry(DateTime.Now, level, msg));

    static async Task WriteLoopAsync()
    {
        var lines = new List<(DateTime Time, string Line)>();
        var flushes = new List<TaskCompletionSource>();
        while (await channel.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            // writer가 죽으면 이후 로그가 모두 사라지고 FlushAsync가 영원히 안 끝남 → 무엇이 던져도 계속 (E22와 같은 취급)
            try
            {
                while (channel.Reader.TryRead(out var e))
                {
                    if (e.Flush is { } f)
                        flushes.Add(f);
                    else
                        lines.Add((e.Time, Format(e.Time, e.Level, e.Message)));
                }

                if (lines.Count > 0)
                {
                    WriteFiles(lines);
                    var batch = lines.Select(l => l.Line).ToList();
                    Action<IReadOnlyList<string>>? handlers;
                    lock (recentSync)
                    {
                        foreach (var l in batch)
                        {
                            recent.Enqueue(l);
                            if (recent.Count > RecentMax)
                                recent.Dequeue();
                        }
                        handlers = Written; // Subscribe와 같은 잠금: 이 묶음은 recent 또는 handler 중 한쪽으로만
                    }
                    handlers?.Invoke(batch);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                lines.Clear();
                foreach (var f in flushes)
                    f.TrySetResult();
            }
            if (flushes.Count == 0)
                await Task.Delay(BatchIntervalMs).ConfigureAwait(false);
            flushes.Clear();
        }
    }

    // 날짜별 파일. 쓰기 실패는 삼킴 (E22)
    static void WriteFiles(List<(DateTime Time, string Line)> lines)
    {
        if (dir is not { } d)
            return;
        try
        {
            Directory.CreateDirectory(d);
            foreach (var day in lines.GroupBy(l => l.Time.Date))
                File.AppendAllLines(Path.Combine(d, $"{day.Key:yyyyMMdd}.log"), day.Select(l => l.Line));
        }
        catch (Exception)
        {
            // 잠김·권한·잘못된 경로 등 무엇이든 (화면 로그는 계속)
        }
    }
}
