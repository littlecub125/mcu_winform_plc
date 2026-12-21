using Hmi.Ap.Util;
using Xunit;

namespace Hmi.Tests;

public class LogTests
{
    [Fact]
    public void Format_LevelLetter()
    {
        var t = new DateTime(2026, 10, 24, 9, 5, 7, 42);
        Assert.Equal("09:05:07.042 [I] a", Log.Format(t, LogLevel.Info, "a"));
        Assert.Equal("09:05:07.042 [W] b", Log.Format(t, LogLevel.Warn, "b"));
        Assert.Equal("09:05:07.042 [E] c", Log.Format(t, LogLevel.Error, "c"));
    }

    [Fact]
    public async Task Written_BatchedInOrder_AfterFlush()
    {
        var got = new List<string>();
        Action<IReadOnlyList<string>> h = lines =>
        {
            lock (got)
                got.AddRange(lines);
        };
        Log.Written += h;
        try
        {
            string tag = Guid.NewGuid().ToString("N")[..8];
            for (int i = 0; i < 50; i++)
                Log.Info($"{tag} {i}");
            Log.Error($"{tag} end");
            await Log.FlushAsync();

            List<string> mine;
            lock (got)
                mine = got.Where(l => l.Contains(tag)).ToList();
            Assert.Equal(51, mine.Count);
            Assert.EndsWith($"{tag} 0", mine[0]);
            Assert.Contains($"[E] {tag} end", mine[^1]);
        }
        finally
        {
            Log.Written -= h;
        }
    }

    [Fact]
    public async Task Subscribe_ReturnsEarlierLines_ThenDeliversLater()
    {
        string tag = Guid.NewGuid().ToString("N")[..8];
        Log.Info($"{tag} before");
        await Log.FlushAsync();

        var later = new List<string>();
        Action<IReadOnlyList<string>> h = lines =>
        {
            lock (later)
                later.AddRange(lines);
        };
        var recent = Log.Subscribe(h);
        try
        {
            Log.Info($"{tag} after");
            await Log.FlushAsync();

            Assert.Contains(recent, l => l.EndsWith($"{tag} before"));
            Assert.DoesNotContain(recent, l => l.Contains($"{tag} after"));
            lock (later)
            {
                Assert.Contains(later, l => l.EndsWith($"{tag} after"));
                Assert.DoesNotContain(later, l => l.Contains($"{tag} before"));
            }
        }
        finally
        {
            Log.Written -= h;
        }
    }

    [Fact]
    public async Task SubscriberException_DoesNotStopWriter()
    {
        Action<IReadOnlyList<string>> bad = lines => throw new InvalidOperationException("boom");
        Log.Written += bad;
        Log.Info("x");
        await Log.FlushAsync();
        Log.Written -= bad;

        var seen = new TaskCompletionSource();
        Action<IReadOnlyList<string>> ok = lines => seen.TrySetResult();
        Log.Written += ok;
        Log.Info("y");
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Log.Written -= ok;
    }

    [Fact]
    public void DeleteOlderThan_RemovesOnlyOldDatedFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "skel-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "20260901.log"), "");
            File.WriteAllText(Path.Combine(dir, "20261020.log"), "");
            File.WriteAllText(Path.Combine(dir, "notes.log"), "");
            Log.Configure(dir);
            Log.DeleteOlderThan(30, new DateTime(2026, 10, 24));

            Assert.False(File.Exists(Path.Combine(dir, "20260901.log")));
            Assert.True(File.Exists(Path.Combine(dir, "20261020.log")));
            Assert.True(File.Exists(Path.Combine(dir, "notes.log")));
        }
        finally
        {
            Log.Configure(null);
            Directory.Delete(dir, true);
        }
    }
}
