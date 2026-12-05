# Changelog

All notable changes to this project are documented here.

## Unreleased

### Added
- GitHub Actions CI workflow: restore, build and test on windows-latest with .NET 10.
- Repo standards test: every owned project declares Nullable and ImplicitUsings and targets net10.0.
- Package readme: README.md is packed into the NuGet package.

### Changed
- Process runner, command line and elevation helpers moved in from Common.
- Nullable and ImplicitUsings declared in project files.
- Elevation tests marked Windows-only.
- README rewritten to describe the library and install from a local feed.