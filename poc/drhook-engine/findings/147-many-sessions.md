# Finding 147 — a thousand sessions in a row: drhook-mcp levels off, and every program it ended left its runtime's files behind

**Status:** measured 2026-12-23 on omega (macOS 27.0.1 arm64), omega-ubuntu (Ubuntu 26.04.1 arm64) and omega-windows (Windows 11 arm64), drhook-mcp and its
workers on .NET 11.0.1, the debugged programs on 10.0.16. The files are removed since the same day.

## Why

ADR-016's production gate "Resource stability": long sequences of sessions stay within the thread, memory, handle and temporary-file budgets. Nothing
had measured it.

## The probe

[`147-many-sessions.cs`](../147-many-sessions.cs) drives drhook-mcp's own tools and supervisor. Its sessions end in turn by `drhook_stop`, by the program's own end,
by `drhook_kill`, and, for programs the probe starts and DrHook attaches to, by `drhook_detach` and by a snapshot followed by a `drhook_stop`.

## What drhook-mcp keeps

All 3,000 sessions ended as expected, with no anomaly and no worker left.

| After sessions | omega: threads, descriptors, RSS, heap | omega-ubuntu | omega-windows (handles) |
|---|---|---|---|
| 0 | 10, 41, 68 MB, 7.7 MB | 7, 41, 60 MB, 4.1 MB | 8, 226, 33 MB, 0.4 MB |
| 100 | 19, 93, 151 MB, 12.9 MB | 15, 94, 137 MB, 6.5 MB | 14, 292, 69 MB, 0.9 MB |
| 400 | 18, 105, 162 MB, 13.0 MB | 15, 104, 169 MB, 6.8 MB | 12, 295, 71 MB, 1.0 MB |
| 1,000 | 18, 105, 172 MB, 12.9 MB | 14, 104, 161 MB, 7.3 MB | 12, 294, 75 MB, 0.9 MB |

Threads and handles level off by 400 sessions at the latest. The managed heap does on omega and omega-windows. On omega-ubuntu it grew by 0.8 MB over the last 900
sessions; whether that levels off is not known. The resident memory varies by 20 MB from one reading to the next, and shows no trend beyond that.

## What the programs left

On Linux and macOS a running .NET program has three files in the temporary directory: its diagnostic socket and the debugger's two pipes.

| Ended by | Files left, each | |
|---|---|---|
| itself | 0 | the runtime deletes them |
| `drhook_stop`: SIGTERM, with no handler for it | 3 | |
| `drhook_kill`: SIGKILL while attached | 1 | the socket; the debugger deletes the pipes |

So about 2,000 files in 1,000 sessions, 800 of them of programs that DrHook ended and the rest of the probe's own. omega held 22,383 of them on 2026-12-23, of every .NET
program that a signal had ended there, the oldest from November 4: macOS does not clear them. They do little harm: the search for running .NET programs, which goes through
10,035 such sockets on omega, takes 15 ms.

## What changed

Once the end of a program that DrHook launched has been read, its three files are deleted (`ProcessLifetime.DeleteRuntimeFilesOf`): after a stop, a kill, a failed
launch, and the end of a discarded worker's target. The names carry the PID and the start time, so no other process's file is meant: 524 PIDs occurred more than once among
omega's. Nothing of an attached program is touched. In 250 sessions afterwards the stopped and the killed programs left none.

**2026-12-26, the worker's own.** drhook-worker is a .NET program too, and the change above left it out: one that drhook-mcp discarded left its own three files. They are
now deleted when drhook-mcp lets go of a worker that has ended, however it ended. `WorkerTest.AWorkerThatStopsAnswering_…` asserts it, and failed before the change.

The integration suite left 65 files in a run on omega: 9 of three discarded workers, the rest of targets that the tests themselves kill. The run now deletes at its end the
runtime files that came during it and whose program no longer runs. The same run then left none.

## Not closed

- A program that DrHook launched and left running, and that a signal ends after its worker is gone, leaves them.
- The files from before are still there.
- The budgets themselves: ADR-016 names none in numbers. These are the measured levels.
