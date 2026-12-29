# AiDevHelpers.ProcessHelpers

Shared process helpers for AiDevHelpers: a process runner, command line handling, and elevation checks.

## Contents

Namespace `AiDevHelpers.Common.Processes`:

- `CommandRunner.RunAsync`: runs a child process to completion and captures both streams. Arguments are passed as a list, so no shell sees them. It kills the process tree on timeout (default 10 minutes), on cancellation, and after `NoOutputTimeout` without output. Each stream is capped at `MaxOutputChars`, keeping the start.
- `CommandLine.Split`: splits a command-line string into arguments; whitespace separates, double quotes group.
- `ProcessElevation`: reads whether a process, by pid or the current one, is elevated (Windows; `Unknown` elsewhere).

Namespace `AiDevHelpers.Common.Progress`:

- `ProgressPulse`, `IProgressSink`, `ProgressContext`: a heartbeat for long-running steps that reports when one has gone quiet.

## Use

```csharp
using AiDevHelpers.Common.Processes;

var result = await CommandRunner.RunAsync(new CommandRequest
{
    FileName = "dotnet",
    Arguments = ["--version"],
    Timeout = TimeSpan.FromMinutes(1),
});

if (result.Success)
{
    Console.WriteLine(result.StdOut);
}
```

A start failure, timeout or non-zero exit is reported in the result (`Launched`, `TimedOut`, `Silent`, `ExitCode`), not thrown. Cancellation throws.

## Install

Releases from `main` are prereleases on the AiDevHelpers GitHub Packages feed (`https://nuget.pkg.github.com/AiDevHelpers/index.json`), which needs a GitHub token with `read:packages`. With that source configured:

```powershell
dotnet add package AiDevHelpers.ProcessHelpers --prerelease
```

## Target

- .NET 10 (`net10.0`)
- Windows-specific APIs are used by the elevation helpers.

