using AiDevHelpers.Common.Processes;
using AiDevHelpers.Common.Progress;
using Xunit;

namespace AiDevHelpers.Common.Tests;

public sealed class ProgressPulseTests
{
    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class ListSink : IProgressSink
    {
        public List<ProgressNote> Notes { get; } = [];

        public void Report(ProgressNote note) => Notes.Add(note);
    }

    [Fact]
    public void SnapshotReportsElapsedTimeAndCurrentItem()
    {
        var clock = new FakeClock();
        var pulse = new ProgressPulse(new ListSink(), "build", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60), clock);

        clock.Advance(TimeSpan.FromSeconds(20));
        pulse.Touch("Core");
        clock.Advance(TimeSpan.FromSeconds(5));
        var note = pulse.Snapshot();

        Assert.Equal("build", note.Phase);
        Assert.Equal("Core", note.Current);
        Assert.Equal(TimeSpan.FromSeconds(25), note.Elapsed);
        Assert.Equal(TimeSpan.FromSeconds(5), note.SinceActivity);
        Assert.False(note.Stalled);
    }

    [Fact]
    public void QuietForTheThresholdIsStalled()
    {
        var clock = new FakeClock();
        var pulse = new ProgressPulse(new ListSink(), "test", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60), clock);

        clock.Advance(TimeSpan.FromSeconds(60));

        Assert.True(pulse.Snapshot().Stalled);
    }

    [Fact]
    public void TouchClearsTheStall()
    {
        var clock = new FakeClock();
        var pulse = new ProgressPulse(new ListSink(), "test", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60), clock);
        clock.Advance(TimeSpan.FromSeconds(90));
        pulse.Touch();

        Assert.False(pulse.Snapshot().Stalled);
    }

    [Fact]
    public async Task RunSendsNotesUntilCancelled()
    {
        var sink = new ListSink();
        var pulse = new ProgressPulse(sink, "build", TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(60));
        using var cancel = new CancellationTokenSource();

        var run = pulse.RunAsync(cancel.Token);
        // Wait for the notes rather than a fixed delay: a loaded machine can run the 20 ms timer late.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (sink.Notes.Count < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        cancel.Cancel();
        await run;

        Assert.True(sink.Notes.Count >= 2);
        Assert.All(sink.Notes, note => Assert.Equal("build", note.Phase));
    }

    [Fact]
    public async Task CommandRunnerSendsHeartbeatsWhileASilentProcessRuns()
    {
        var sink = new ListSink();
        var result = await CommandRunner.RunAsync(new CommandRequest
        {
            FileName = "cmd.exe",
            Arguments = ["/c", "ping -n 4 127.0.0.1 >nul"],
            Progress = sink,
            ProgressPhase = "silent",
            ProgressInterval = TimeSpan.FromMilliseconds(100),
            StallAfter = TimeSpan.FromSeconds(60),
        });

        Assert.True(result.Success);
        Assert.NotEmpty(sink.Notes);
        Assert.All(sink.Notes, note => Assert.Equal("silent", note.Phase));
    }

    [Fact]
    public async Task AmbientSinkReceivesHeartbeatsWithoutAnExplicitOne()
    {
        var sink = new ListSink();
        using (ProgressContext.Use(sink))
        {
            var result = await CommandRunner.RunAsync(new CommandRequest
            {
                FileName = "cmd.exe",
                Arguments = ["/c", "ping -n 4 127.0.0.1 >nul"],
                ProgressInterval = TimeSpan.FromMilliseconds(100),
                StallAfter = TimeSpan.FromSeconds(60),
            });

            Assert.True(result.Success);
            Assert.True(sink.Notes.Count > 0,
                $"no heartbeat: launched={result.Launched} exit={result.ExitCode} timedOut={result.TimedOut} silent={result.Silent} stdout={result.StdOut}");
        }

        Assert.NotEmpty(sink.Notes);
        Assert.Null(ProgressContext.Current);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveIntervalIsRefused(int seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ProgressPulse(new ListSink(), "build", TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(60)));
    }
}

