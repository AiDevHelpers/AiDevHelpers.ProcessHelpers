# Changelog

All notable changes to this project are documented here.

## Unreleased

### Added
- GitHub Actions CI workflow: restore, build and test on windows-latest with .NET 10.
- Repo standards test: every owned project declares Nullable and ImplicitUsings and targets net10.0.
- Package readme: README.md is packed into the NuGet package.
- CI publishes the package to GitHub Packages on pushes to `main`.
- Progress heartbeat (`ProgressPulse`, `ProgressContext`) for long-running commands.

### Changed
- Process runner, command line and elevation helpers moved in from Common.
- Nullable and ImplicitUsings declared in project files.
- Elevation tests marked Windows-only.
- README rewritten to describe the library and install from a local feed.

### Fixed
- A process tree that can only be partly killed no longer makes a timed out or cancelled run throw.
- Running a command no longer builds a string per output chunk without an `OnOutput` listener, or leaves a 5 second timer behind.
- CI publish: the package push now finds the packed .nupkg on Windows.
- A throwing `OnOutput` callback no longer stops output capture; it is reported in `CommandResult.OnOutputError`.
- Invalid settings are refused before the child process starts, and a failure after start kills the process tree.
- Cancelling a run now stops its heartbeat.
- Output still open when the run ends is flagged as truncated.
