# ADR-0014: Target .NET 11

- Status: Accepted
- Date: 2026-11-27

## Context

All projects targeted `net10.0` and `global.json` pinned SDK 10.0.100. The
.NET 11 SDK (11.0.100) and runtime (11.0.0) are available, and the
dependencies in `Directory.Packages.props` already include 11.0.0 packages.
The repository is pre-1.0, so the target framework can still change.

## Decision

- All source, test, and sample projects target `net11.0`.
- `global.json` pins SDK 11.0.100 with `rollForward: latestFeature`.
- CI and the publish workflow install the `11.0.x` SDK.
- ADR-0003 and ADR-0005 mention `net10.0`. They describe the state when they
  were accepted and are not rewritten. The pinned dependency versions in those
  ADRs are unchanged and still build on `net11.0`.

## Consequences

- Consumers of the packages need .NET 11 or later.
- Build, test, and format pass on .NET 11 without code changes.
- A later change of the target framework needs a new ADR.

## References

- .NET 11 downloads: [https://dotnet.microsoft.com/download/dotnet/11.0](https://dotnet.microsoft.com/download/dotnet/11.0)
- global.json overview: [https://learn.microsoft.com/en-us/dotnet/core/tools/global-json](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json)
