# Finding 171 — a launch can stand still after the runtime's first message, and DrHook took it for answered

**Status:** seen and mended 2026-12-27. Why the runtime stands still there is OPEN.

## What was seen

Probe 162, run 52092072111, GitHub's runners, four debugger processes at once and two busy threads beside. A launch gave no first stop:

| | Launches that stood still |
|---|---|
| Linux x64 | 2, beside 14,057 sessions that went through |
| Linux arm64 | 3, beside 14,042 |
| macOS arm64 and x64 | 0, beside 6,590 |

All five alike: nothing in 60 s, the target not ended, its five or six threads asleep, and three events told of, the last a `CreateThread`. One target was on
.NET 10 and four on .NET 11, by the probe processes that counted them. An ordinary launch on omega tells of `CreateProcess`,
`CreateAppDomain`, `LoadAssembly`, `LoadModule`, `NameChange`, `CreateThread`, in that order, on both versions. With three events in all, the first module was not among them.

The run before (52077789157) had 12 launches without a first stop, and did not say more of them.

## DrHook's part

DrHook makes a launch once more when the runtime does not answer (ADR-016 6.8), and took the first message, `CreateProcess`, for the answer. In these launches it came,
so the caller was left to wait for a stop that never would. DrHook 1.12.0 has the same check.

Now a launch counts as answered when its first module is told of. That is .NET's own library, and none of the program's code runs before it, so launching again
repeats nothing, as before. The bound is the same 10 s.

`LaunchRepeatedTest` freezes a target when its process is told of. With the old check the program is launched once; with the new one twice, and the second reaches its first stop.

On Windows the frozen target holds up the `Continue` after that message. DrHook's callback thread came back from it only when the target was ended, after its queue had
been let go, and raised a `WorkerException` that told of nothing new. It ends quietly then, since the loss is recorded.

## With the new check, where it happens

Probe 162 again at `80ae6a3a`, run 52099409659, the same runners and load:

| | Sessions | Launched again: no first message | Launched again: a first message, no module | No first stop |
|---|---|---|---|---|
| Linux x64 | 14,820 | 6 | **4** | 0 |
| Linux arm64 | 14,316 | 3 | **4** | 0 |
| macOS arm64 and x64 | 6,252 | 0 | 0 | 0 |

The 8 in bold are launches that the old check would have left waiting. Each second launch reached its first stop and its breakpoint, as did the 9 of the kind known before.

## Not shown

- Why the runtime stands still. Finding 125's lost `SYNC_COMPLETE` is the nearest thing known; there the first message was missing too.
- Whether drhook-mcp meets it. These debugger processes run one session after another, and it starts a fresh one for each.
