# ADR-011: SDK 11 Builds for .NET 10 — One Repository, Two SDKs

**Status:** Accepted — 2026-12-22

**Revised 2026-12-23,** accepted by Martin the same day: what is built runs on .NET 11 where it is installed (decisions 3
and 5). The installed tools follow with the next version ([steps of the revision](#steps-of-the-revision)).

## Context

.NET 11 is released, and its SDK also builds for .NET 10. Martin wants it on the development machines and in CI. One
machine cannot follow: .NET 11 needs an x64 CPU of `x86-64-v2`, and elite's Athlon II X4 640 is older. Neither the
runtime nor the SDK starts there. elite runs mercuryd, and builds and tests the repository.

Martin, 2026-12-22: elite continues with SDK 10 while the other machines and CI go to .NET 11, "until we use newer C#
features"; then "we can stop building on elite and install from binaries instead".

Martin, 2026-12-23: "I think we should start running on .NET 11 where we can, even if we do not need C# 15 yet. It's a
'fail early' thing." While .NET 10 is still there, a failure on .NET 11 can be compared with it.

## Decision

1. **The newest released SDK installed builds the repository, from SDK 10 up.** `global.json` says `latestMajor`, with
   `allowPrerelease` false. That is SDK 11 where it is installed, and SDK 10 on elite. A later major version is picked
   in the same way once it is installed.
2. **What is built stays the same:** target `net10.0`, `LangVersion` 14. A package built with either SDK runs on .NET
   10, elite included.
3. **What is built runs on the newest released .NET installed, from .NET 10 up.** `Directory.Build.props` sets
   `RollForward` to `LatestMajor`, so the same build runs on .NET 11 where it is installed, and on .NET 10 on elite. A
   preview is not picked.
   - DrHook's debug targets say for themselves which runtime they want, since the setting would move them too, and then
     nothing would debug .NET 10. Its integration tests run against targets on both. A probe's target does the same.
   - The .NET 10 runtime stays installed beside SDK 11, for those targets and to compare with.
   - A live store is opened on .NET 11 only after a run on a copy, as with every release.
4. **A single-file app in the repository is built for `net10.0`** (`Directory.Build.props`), whichever SDK builds it.
   SDK 11 would otherwise build it for .NET 11, and a debugger process holds one runtime version
   ([finding 86](../../poc/drhook-engine/findings/86-debugger-locked-to-one-runtime-version.md)). An app's own
   `#:property TargetFramework` still decides.
5. **CI holds both ends.** The six platforms build with SDK 11 and test on .NET 11, DrHook's integration tests against
   targets on .NET 10 and then on .NET 11. Two more jobs, on Linux x64, have one .NET alone and run every test. With
   .NET 10 alone that is elite's case, and no other job tests on .NET 10. With .NET 11 alone nothing can fall back on
   .NET 10.

## What ends it

**C# 15 is a decision of its own.** `LangVersion` is the switch, and SDK 10 refuses 15 (`CS1617`). With it:

- `global.json` asks for SDK 11. The job with .NET 10 alone then builds with SDK 11 and runs the tests on the .NET 10
  runtime, which is what elite will do.
- elite stops building, and installs the packages of a release ([ADR-012](ADR-012-releases-on-github.md)). It keeps SDK
  10, which `dotnet tool install` needs. An install from packages has not been tried on elite.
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

CI tried Windows, macOS x64 and Linux arm64 first, and passes on all of them (`fd60056f`).

**Running on .NET 11, for the revision, 2026-12-23.** `RollForward` set in scratch clones of `fd60056f` or later:

- A packed `mercury-mcp` on zbook, its runtime read in `/proc`: 11.0.1 with both installed, 10.0.16 with .NET 10 alone,
  11.0.1 with .NET 11 alone.
- Mercury's five projects on zbook, on 11.0.1: 6,950 tests, 1 failed. `Singleton_ConcurrentAccess_ThreadSafe` compares
  a count of the whole test process before and after, and another test gave back a slot between. That is not .NET 11's.
- DrHook's integration tests on omega (macOS arm64), by sky-omega. With the debugger on 11 and its targets on 10, none
  of 103 failed. With both on 11 the suite crashed: when a target is killed at a breakpoint, `mscordbi` refuses the
  detach, and DrHook freed its callback object anyway (finding 142). With that fixed, 5 of 103 failed: three expect
  what .NET 10 does, one checks a timeout's wording, and one missed a process in a listing once, cause not known.
- The garbage collection stall under a debugger ([finding 129](../../poc/drhook-engine/findings/129-gc-stall.md)) on
  omega, by sky-omega: on 10.0.16 in 5 of 5 runs, up to 26 s. On 11.0.1 in none of 35, the longest beat 60 ms.
- One `drhook-mcp` package on macOS arm64, Linux arm64 and Windows arm64 (sky-omega), and on Linux x64 (zbook): it ran
  on 11.0.1 and debugged targets on both. On Linux x64 with .NET 10 alone it ran on 10.0.16.

**The setting with DrHook's fixes, 2026-12-23,** on zbook at `5b37d305`, every test of the solution:

| Installed | Tests ran on | DrHook's targets on | Tests | Failed |
|---|---|---|---|---|
| both | 11.0.1 | 10.0.16 | 7,410 | 0 |
| both | 11.0.1 | 11.0.1 | DrHook's integration tests, 104 | 0 |
| .NET 10 alone | 10.0.16 | 10.0.16 | 7,410 | 0 |
| .NET 11 alone | 11.0.1 | 11.0.1 | 7,410 | 0 |

## Steps of the revision

1. DrHook's fix for finding 142 and its tests (sky-omega), and `Singleton_ConcurrentAccess_ThreadSafe`.
2. The setting, the debug targets' own, and CI's jobs, in one commit.
3. The next version, after a run on a copy with .NET 11. Installed on zbook and omega on Martin's word, then on elite,
   where nothing changes.
