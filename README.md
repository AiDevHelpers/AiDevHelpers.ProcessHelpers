# AiDevHelpers.ProcessHelpers

Shared process helpers for AiDevHelpers: a process runner, command line handling, and elevation checks.

## Contents

- Process runner: starts and manages child processes.
- Command line: builds and parses command lines.
- Elevation: detects whether the current process is elevated (Windows).

## Install

Add the package from a NuGet source, for example the local feed:

```powershell
dotnet add package AiDevHelpers.ProcessHelpers --source F:\LocalNuget
```

## Target

- .NET 10 (`net10.0`)
- Windows-specific APIs are used by the elevation helpers.

