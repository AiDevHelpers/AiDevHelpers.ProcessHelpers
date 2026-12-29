using System.Diagnostics;
using AiDevHelpers.Common.Processes;
using AiDevHelpers.Common.Progress;
using Xunit;

namespace AiDevHelpers.Common.Tests;

public sealed class CommandRunnerFailureTests
{
    private static CommandRequest Ps(string command) => new()
    {
        FileName = "powershell.exe",
        Arguments = ["-NoProfile", "-NonInteractive", "-Command", command],
        Timeout = TimeSpan.FromSeconds(30),
    };

    private sealed class CountingSink : IProgressSink
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Report(ProgressNote note) => Interlocked.Increment(ref _count);
    }

    /// <summary><c>Process.Kill(entireProcessTree: true)</c> reports descendants it could not end this way.</summary>
    [Fact]
    public void APartlyKilledTreeDoesNotEscapeAsAnException() =>
        Assert.True(CommandRunner.IsKillFailure(new AggregateException()));

    [Fact]
    public async Task AThrowingOnOutput_DoesNotStopTheCapture()
    {
        var result = await CommandRunner.RunAsync(Ps("Write-Output ('x' * 200000); Write-Output done") with
        {
            OnOutput = _ => throw new InvalidOperationException("boom"),
        });

        Assert.True(result.Success);
        Assert.Contains("done", result.StdOut);
        Assert.False(result.StdOutTruncated);
        Assert.Equal("boom", result.OnOutputError);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("noOutput")]
    [InlineData("interval")]
    [InlineData("stall")]
    [InlineData("phase")]
    public async Task ABadSetting_IsRefusedBeforeTheProcessStarts(string setting)
    {
        var started = false;
        var request = Ps("exit 0") with { Progress = new CountingSink(), OnStarted = _ => started = true };
        request = setting switch
        {
            "timeout" => request with { Timeout = TimeSpan.FromSeconds(-5) },
            "noOutput" => request with { NoOutputTimeout = TimeSpan.Zero },
            "interval" => request with { ProgressInterval = TimeSpan.Zero },
            "stall" => request with { StallAfter = TimeSpan.Zero },
            _ => request with { ProgressPhase = " " },
        };

        await Assert.ThrowsAnyAsync<ArgumentException>(() => CommandRunner.RunAsync(request));

        Assert.False(started);
    }

    [Fact]
    public async Task AThrowingOnStarted_KillsTheProcess()
    {
        var pid = 0;
        var request = Ps("Start-Sleep -Seconds 30") with
        {
            OnStarted = p =>
            {
                pid = p.Id;
                throw new ApplicationException("boom");
            },
        };

        await Assert.ThrowsAsync<ApplicationException>(() => CommandRunner.RunAsync(request));

        try
        {
            using var child = Process.GetProcessById(pid);
            Assert.True(child.WaitForExit(TimeSpan.FromSeconds(10)));
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }

    [Fact]
    public async Task Cancelling_StopsTheHeartbeat()
    {
        var sink = new CountingSink();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var request = Ps("Start-Sleep -Seconds 30") with { Progress = sink, ProgressInterval = TimeSpan.FromMilliseconds(50) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommandRunner.RunAsync(request, cancel.Token));
        await Task.Delay(200);
        var after = sink.Count;
        await Task.Delay(500);

        Assert.Equal(after, sink.Count);
    }
}
