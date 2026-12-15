using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.Tests;

public class LaunchLogWriterTests
{
    [Fact]
    public void FailedBatchStaysBeforeLateLinesAndIsNotReplayedTwice()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "test.log");
        LaunchLogWriter.SafeWrite(path, "start\n");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            LaunchLogWriter.SafeAppend(path, "one\n");
            LaunchLogWriter.FlushQueue(path);
            LaunchLogWriter.SafeAppend(path, "two\n");
            LaunchLogWriter.FlushQueue(path);
        }
        LaunchLogWriter.SafeAppend(path, "crash\n");
        LaunchLogWriter.FlushQueue(path);
        LaunchLogWriter.FlushQueue(path);
        Assert.Equal("start\none\ntwo\ncrash\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task FinalFlushAndTimerRacingProducerKeepSequence()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "test.log");
        var ct = TestContext.Current.CancellationToken;
        await Task.WhenAll(Task.Run(() =>
        {
            for (int i = 0; i < 3000; i++) LaunchLogWriter.SafeAppend(path, $"{i}\n");
        }, ct), Task.Run(() =>
        {
            for (int i = 0; i < 200; i++) LaunchLogWriter.FlushQueue(path);
        }, ct), Task.Run(LaunchLogWriter.FlushAll, ct));
        LaunchLogWriter.FlushQueue(path);
        Assert.Equal(Enumerable.Range(0, 3000).Select(i => i.ToString()), File.ReadAllLines(path));
    }
}
