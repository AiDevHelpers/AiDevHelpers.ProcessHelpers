using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using AiDevHelpers.Common.Progress;

namespace AiDevHelpers.Common.Processes;

/// <summary>What to run and how long to let it run.</summary>
public sealed record CommandRequest
{
    /// <summary>Executable name or path. Never a shell command line.</summary>
    public required string FileName { get; init; }

    /// <summary>Arguments, one entry each; they are passed through <see cref="ProcessStartInfo.ArgumentList" /> so no shell or parser sees them.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    /// <summary>The process tree is killed when this elapses. Default 10 minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Per stream; output beyond this is drained and dropped, never blocks the child. Default 4 million characters.</summary>
    public int MaxOutputChars { get; init; } = 4_000_000;

    /// <summary>Environment overrides; a null value removes the variable.</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    /// <summary>Called once, right after the process starts (for example to record it in a process registry).</summary>
    public Action<Process>? OnStarted { get; init; }

    /// <summary>
    /// When set, the process tree is killed after this long without any output on either stream, and the result says
    /// <see cref="CommandResult.Silent" />. For scripts that hang while waiting on something the caller cannot see.
    /// </summary>
    public TimeSpan? NoOutputTimeout { get; init; }

    /// <summary>
    /// Called with each chunk of text as it arrives, from the reader threads; stdout and stderr chunks can arrive at the
    /// same time. Keep it quick. An exception it throws does not stop the command or the capture; the first one is
    /// reported in <see cref="CommandResult.OnOutputError" />.
    /// </summary>
    public Action<string>? OnOutput { get; init; }

    /// <summary>
    /// When set, a heartbeat goes to this sink every <see cref="ProgressInterval"/> while the process runs, so the caller
    /// can tell a quiet step from a stuck one. Output and <see cref="OnOutput"/> chunks count as activity. Off by default.
    /// </summary>
    public IProgressSink? Progress { get; init; }

    /// <summary>What the heartbeat says is running. Defaults to the file name.</summary>
    public string? ProgressPhase { get; init; }

    /// <summary>How often the heartbeat goes out. Default 15 seconds.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long without activity before a heartbeat reports the step as stalled. Default 60 seconds.</summary>
    public TimeSpan StallAfter { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>Outcome of a <see cref="CommandRunner.RunAsync" /> call. Ordinary failures are data, not exceptions.</summary>
public sealed record CommandResult
{
    /// <summary>False when the executable could not be started at all (missing, not executable).</summary>
    public bool Launched { get; init; } = true;

    /// <summary>Why it did not start, when <see cref="Launched" /> is false.</summary>
    public string? LaunchError { get; init; }

    public int ExitCode { get; init; }

    public string StdOut { get; init; } = "";

    public string StdErr { get; init; } = "";

    /// <summary>True when the timeout elapsed and the process tree was killed.</summary>
    public bool TimedOut { get; init; }

    /// <summary>True when <see cref="CommandRequest.NoOutputTimeout" /> elapsed without output and the process tree was killed.</summary>
    public bool Silent { get; init; }

    /// <summary>True when <see cref="StdOut" /> is incomplete: over the cap, or the stream was still open when the run ended.</summary>
    public bool StdOutTruncated { get; init; }

    /// <summary>The same as <see cref="StdOutTruncated" />, for <see cref="StdErr" />.</summary>
    public bool StdErrTruncated { get; init; }

    /// <summary>The message of the first exception <see cref="CommandRequest.OnOutput" /> threw, else null.</summary>
    public string? OnOutputError { get; init; }

    public bool Success => Launched && !TimedOut && !Silent && ExitCode == 0;
}

/// <summary>
///     The one place that starts a child process, runs it to completion and captures its output. Reads both
///     streams concurrently (a child that fills one pipe while the other is open never blocks), applies a timeout,
///     kills the whole process tree on timeout or cancellation, caps captured output, and disposes the process.
///     Long-lived or interactive launches (IDEs, terminals, services) are not run-to-completion and live elsewhere.
/// </summary>
public static class CommandRunner
{
    public static async Task<CommandResult> RunAsync(CommandRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.NoOutputTimeout is { } noOutput)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(noOutput, TimeSpan.Zero, nameof(request.NoOutputTimeout));
        }

        // Everything that can refuse a setting is built before the child starts.
        using CancellationTokenSource timeoutSource = new();
        // An explicit sink wins; otherwise the running tool call's sink, if any, gets the heartbeat.
        IProgressSink? sink = request.Progress ?? ProgressContext.Current;
        ProgressPulse? pulse = sink is null
            ? null
            : new ProgressPulse(sink, request.ProgressPhase ?? request.FileName, request.ProgressInterval, request.StallAfter);
        // Throws for a timeout out of range; the clock starts again once the child is running.
        timeoutSource.CancelAfter(request.Timeout);

        ProcessStartInfo info = new(request.FileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // The server's own stdin is the MCP stdio pipe. A child must not inherit it, so give it an input that ends at once.
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
        {
            info.WorkingDirectory = request.WorkingDirectory;
        }

        foreach (string argument in request.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (request.Environment is not null)
        {
            foreach ((string key, string? value) in request.Environment)
            {
                if (value is null)
                {
                    _ = info.Environment.Remove(key);
                }
                else
                {
                    info.Environment[key] = value;
                }
            }
        }

        using Process process = new() { StartInfo = info };
        try
        {
            if (!process.Start())
            {
                return new CommandResult { Launched = false, LaunchError = $"{request.FileName} did not start." };
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or DirectoryNotFoundException)
        {
            return new CommandResult { Launched = false, LaunchError = ex.Message };
        }

        // From here the child is running: whatever goes wrong, it must not be left behind.
        using CancellationTokenSource pulseStop = new();
        try
        {
            timeoutSource.CancelAfter(request.Timeout);
            try
            {
                request.OnStarted?.Invoke(process);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // Tracking is best effort: a process that already exited cannot be recorded.
            }

            try
            {
                process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                // The child already exited.
            }

            long lastOutput = Stopwatch.GetTimestamp();
            string? onOutputError = null;
            void Touch(char[] chunk, int length)
            {
                Interlocked.Exchange(ref lastOutput, Stopwatch.GetTimestamp());
                pulse?.Touch();
                try
                {
                    if (request.OnOutput is { } listener)
                    {
                        listener(new string(chunk, 0, length));
                    }
                }
                catch (Exception ex)
                {
                    // The caller's code: it must not stop the pipe being drained, or the child blocks.
                    _ = Interlocked.CompareExchange(ref onOutputError, ex.Message, null);
                }
            }

            Capture stdout = new(request.MaxOutputChars, Touch);
            Capture stderr = new(request.MaxOutputChars, Touch);
            Task readOut = stdout.ReadAsync(process.StandardOutput);
            Task readErr = stderr.ReadAsync(process.StandardError);

            // The heartbeat is best effort: a failing sink must never fail the command, so its errors are dropped here.
            Task pulseTask = Task.CompletedTask;
            if (pulse is not null)
            {
                pulseTask = Task.Run(async () =>
                {
                    try
                    {
                        await pulse.RunAsync(pulseStop.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // The step ended, or the sink failed; either way the command goes on.
                    }
                }, CancellationToken.None);
            }

            using CancellationTokenSource silenceSource = new();
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token, silenceSource.Token);
            bool timedOut = false;
            bool silent = false;

            Task watchdog = Task.CompletedTask;
            if (request.NoOutputTimeout is { } quiet)
            {
                watchdog = Task.Run(async () =>
                {
                    try
                    {
                        while (!linked.IsCancellationRequested)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(quiet.TotalMilliseconds / 4, 50, 1000)), linked.Token).ConfigureAwait(false);
                            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref lastOutput)) >= quiet)
                            {
                                silent = true;
                                silenceSource.Cancel();
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // The run ended or was cancelled; nothing left to watch.
                    }
                }, CancellationToken.None);
            }

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                KillTree(process);
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                timedOut = !silent;
            }

            await linked.CancelAsync().ConfigureAwait(false);
            await watchdog.ConfigureAwait(false);
            await pulseStop.CancelAsync().ConfigureAwait(false);
            await pulseTask.ConfigureAwait(false);

            // Killing the tree closes the pipes, so the readers end; the guard keeps a grandchild that
            // inherited a pipe from holding the call open.
            await Task.WhenAll(readOut, readErr).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            return new CommandResult
            {
                ExitCode = timedOut || silent || !process.HasExited ? -1 : process.ExitCode,
                StdOut = stdout.Text,
                StdErr = stderr.Text,
                TimedOut = timedOut,
                Silent = silent,
                StdOutTruncated = stdout.Truncated || !readOut.IsCompleted,
                StdErrTruncated = stderr.Truncated || !readErr.IsCompleted,
                OnOutputError = Volatile.Read(ref onOutputError),
            };
        }
        finally
        {
            // Both are no-ops after a normal run. After a cancellation or a failure they end the child and the heartbeat.
            KillTree(process);
            await pulseStop.CancelAsync().ConfigureAwait(false);
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (IsKillFailure(ex))
        {
            // Already gone, or part of the tree refused to die.
        }
    }

    /// <summary>What <see cref="Process.Kill(bool)" /> throws when there is nothing left to do about a process.</summary>
    internal static bool IsKillFailure(Exception ex) => ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException;

    private sealed class Capture(int max, Action<char[], int>? onChunk = null)
    {
        private readonly StringBuilder _text = new();
        private readonly object _gate = new();

        public bool Truncated { get; private set; }

        public string Text
        {
            get
            {
                lock (_gate)
                {
                    return _text.ToString();
                }
            }
        }

        public async Task ReadAsync(StreamReader reader)
        {
            char[] buffer = new char[8192];
            int read;
            try
            {
                while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    lock (_gate)
                    {
                        int room = max - _text.Length;
                        if (room >= read)
                        {
                            _ = _text.Append(buffer, 0, read);
                        }
                        else
                        {
                            if (room > 0)
                            {
                                _ = _text.Append(buffer, 0, room);
                            }

                            Truncated = true; // keep reading and drop: the child must never block on a full pipe
                        }
                    }

                    onChunk?.Invoke(buffer, read);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The pipe closed under us (process killed).
            }
        }
    }
}
