namespace AiDevHelpers.Common.Progress;

/// <summary>One heartbeat from a long-running step.</summary>
/// <param name="Phase">What is running, for example "build" or "test".</param>
/// <param name="Current">The item in progress, when the step knows it (a project name), else null.</param>
/// <param name="Elapsed">Time since the step started.</param>
/// <param name="SinceActivity">Time since the step last reported output or an event.</param>
/// <param name="Stalled">True when <paramref name="SinceActivity"/> has reached the stall threshold.</param>
public sealed record ProgressNote(string Phase, string? Current, TimeSpan Elapsed, TimeSpan SinceActivity, bool Stalled);

/// <summary>Where heartbeats go. The MCP layer turns these into progress notices; a test uses a list.</summary>
public interface IProgressSink
{
    void Report(ProgressNote note);
}

/// <summary>
/// The sink for the tool call that is running now. The MCP layer sets it for a call that carries a progress token; every
/// helper that runs a command then reports through it without being passed a sink. Flows across awaits, ends with the scope.
/// </summary>
public static class ProgressContext
{
    private static readonly AsyncLocal<IProgressSink?> Current_ = new();

    public static IProgressSink? Current => Current_.Value;

    /// <summary>Sets <paramref name="sink"/> for this async flow until the returned scope is disposed.</summary>
    public static IDisposable Use(IProgressSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var previous = Current_.Value;
        Current_.Value = sink;
        return new Restore(previous);
    }

    private sealed class Restore(IProgressSink? previous) : IDisposable
    {
        public void Dispose() => Current_.Value = previous;
    }
}

/// <summary>
/// Keeps a caller informed that a long step is alive. Call <see cref="Touch"/> whenever the step produces output or an
/// event; the pulse sends a <see cref="ProgressNote"/> every interval, and marks the step stalled when nothing has been
/// touched for the stall threshold. It reports only; it never stops the step.
/// </summary>
public sealed class ProgressPulse
{
    private readonly IProgressSink _sink;
    private readonly string _phase;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _stallAfter;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly DateTimeOffset _started;
    private DateTimeOffset _lastActivity;
    private string? _current;

    public ProgressPulse(IProgressSink sink, string phase, TimeSpan interval, TimeSpan stallAfter, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentException.ThrowIfNullOrWhiteSpace(phase);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "The interval must be positive.");
        }

        if (stallAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stallAfter), "The stall threshold must be positive.");
        }

        _sink = sink;
        _phase = phase;
        _interval = interval;
        _stallAfter = stallAfter;
        _clock = clock ?? TimeProvider.System;
        _started = _clock.GetUtcNow();
        _lastActivity = _started;
    }

    /// <summary>Records activity now, and optionally the item in progress.</summary>
    public void Touch(string? current = null)
    {
        lock (_gate)
        {
            _lastActivity = _clock.GetUtcNow();
            if (current is not null)
            {
                _current = current;
            }
        }
    }

    /// <summary>The note as of now. Used by the timer and by tests.</summary>
    public ProgressNote Snapshot()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var since = now - _lastActivity;
            return new ProgressNote(_phase, _current, now - _started, since, since >= _stallAfter);
        }
    }

    /// <summary>Sends a note every interval until <paramref name="ct"/> is cancelled. Returns normally on cancellation.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval, _clock);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                _sink.Report(Snapshot());
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The step ended; no more notes.
        }
    }
}

