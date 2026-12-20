using System;
using System.IO;
using System.Threading;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class RulesFileWatcherTests
{
    private static string TempRulePath() =>
        Path.Combine(Path.GetTempPath(), "cwc_rules_" + Guid.NewGuid().ToString("N"),
            "window_rules.json");

    private static bool WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    [Fact]
    public void RapidFileEvents_CoalesceIntoASingleReload()
    {
        string path = TempRulePath();
        int reloads = 0;
        using var watcher = new RulesFileWatcher(path, () => Interlocked.Increment(ref reloads),
            debounceMs: 20);

        for (int i = 0; i < 5; i++)
            watcher.SimulateFileEvent();

        Assert.True(WaitFor(() => Volatile.Read(ref reloads) > 0), "reload never fired");
        Assert.Equal(1, Volatile.Read(ref reloads));
    }

    [Fact]
    public void ARealFileWrite_TriggersTheReload()
    {
        string path = TempRulePath();
        int reloads = 0;
        using var watcher = new RulesFileWatcher(path, () => Interlocked.Increment(ref reloads),
            debounceMs: 20);

        File.WriteAllText(path, "[]");

        Assert.True(WaitFor(() => Volatile.Read(ref reloads) > 0, 5000),
            "a real file write never reached the reload callback");
    }

    [Fact]
    public void Dispose_CancelsAPendingReloadAndIsIdempotent()
    {
        string path = TempRulePath();
        int reloads = 0;
        var watcher = new RulesFileWatcher(path, () => Interlocked.Increment(ref reloads),
            debounceMs: 10);

        watcher.SimulateFileEvent();
        watcher.Dispose();
        watcher.Dispose();

        Thread.Sleep(80);
        Assert.Equal(0, Volatile.Read(ref reloads));
    }
}