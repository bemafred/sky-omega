# ADR-011: SDK 11 Builds for .NET 10 — One Repository, Two SDKs

**Status:** Accepted — 2026-12-22

## Context

.NET 11 is released, and its SDK also builds for .NET 10. Martin wants it on the development machines and in CI. One
machine cannot follow: .NET 11 needs an x64 CPU of `x86-64-v2`, and elite's Athlon II X4 640 is older. Neither the
runtime nor the SDK starts there. elite runs mercuryd, and builds and tests the repository.

Martin, 2026-12-22: elite continues with SDK 10 while the other machines and CI go to .NET 11, "until we use newer C#
features"; then "we can stop building on elite and install from binaries instead".

## Decision

1. **The newest released SDK installed builds the repository, from SDK 10 up.** `global.json` says `latestMajor`, with
   `allowPrerelease` false. That is SDK 11 where it is installed, and SDK 10 on elite. A later major version is picked
   in the same way once it is installed.
2. **What is built stays the same:** target `net10.0`, `LangVersion` 14. A package built with either SDK runs on .NET
   10, elite included.
3. **The .NET 10 runtime stays installed beside SDK 11.** The tools and the tests run on it.
4. **A single-file app in the repository is built for `net10.0`** (`Directory.Build.props`), whichever SDK builds it.
   SDK 11 would otherwise build it for .NET 11, and a debugger process holds one runtime version
   ([finding 86](../../poc/drhook-engine/findings/86-debugger-locked-to-one-runtime-version.md)). An app's own
   `#:property TargetFramework` still decides.
5. **CI holds both ends.** The six platforms build with SDK 11 and test on .NET 10. Two jobs on Linux x64 have one .NET
   alone. With .NET 10 alone the solution must build and Mercury's tests pass, as on elite. With .NET 11 alone Mercury's
   tests run on the .NET 11 runtime.

## What ends it

**C# 15 is a decision of its own.** `LangVersion` is the switch, and SDK 10 refuses 15 (`CS1617`). With it:

- `global.json` asks for SDK 11, and the job with .NET 10 alone goes.
- elite stops building, and installs packages built elsewhere. It keeps SDK 10, which `dotnet tool install` needs. Where
  the packages are published is not decided, and an install from packages has not been tried on elite.
- Not all of C# 15 works for `net10.0`. Collection expression arguments and labeled `break` do. Unions and closed
  hierarchies need types that only .NET 11 has. Microsoft
  [does not support](https://learn.microsoft.com/dotnet/csharp/language-reference/language-versioning) a C# newer than
  the target's.

**A second target, `net11.0`,** is wanted when code needs a .NET 11 API. SDK 10 does not build a project that lists it
(`NETSDK1045`), even beside `net10.0`.

.NET 10 and .NET 11 are both supported [until 2028-11-14](https://dotnet.microsoft.com/platform/support/policy/dotnet-core).
After that elite has no .NET that is.

## Measured

On zbook (Linux x64), 2026-12-22, this change on `82cf7cbd`, with SDK 11.0.101 and SDK 10.0.405 in directories of their
own. Each built the solution with 0 warnings and 0 errors:

| Installed | Built with | Tests ran on | Tests | Failed |
|---|---|---|---|---|
| both | SDK 11 | 10.0.16 | the whole solution, 7,383 | 0 |
| .NET 10 alone | SDK 10 | 10.0.16 | Mercury's five projects, 6,950 | 0 |
| .NET 11 alone | SDK 11 | 11.0.1 | Mercury's five projects, 6,950 | 0 |

Packages made with SDK 11 were installed there with SDK 10, and `mercury` ran from them.

On omega (macOS arm64), by sky-omega, at `68ec67a9`, DrHook's tests from an SDK 11 build:

- On runtime 10.0.16 they passed, after one hang that did not come back
  ([finding 139](../../poc/drhook-engine/findings/139-suspension-never-completes.md)). SDK 11's part in it is not known.
- On 11.0.1 three integration tests failed, which assume how .NET 10 behaves. So the job with .NET 11 alone runs
  Mercury's tests, and not DrHook's.

Windows, macOS x64 and Linux arm64 are first tried by CI.
