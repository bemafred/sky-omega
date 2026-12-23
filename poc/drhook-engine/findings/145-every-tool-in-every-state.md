# Finding 145 — every drhook tool in every state a session can be in

**Status:** run on omega (macOS 27.0.1 arm64), omega-ubuntu (Ubuntu 26.04.1 arm64) and omega-windows (Windows 11 arm64), each on .NET 10.0.16
and 11.0.1, 2026-12-23. What it found is fixed.

## Why

Findings 140, 141 and 142 were three states nobody had tried, each met by chance: a target that had ended, one that ran, one that was
killed at a stop. Probe 145 tries them all. It uses drhook-mcp's own tool class and supervisor, with a worker process per
session, and a fresh session for every call.

## The states and the tools

Twenty-six calls (the 25 tools, `drhook_continue` with and without waiting) in nine states: no session; at a breakpoint; at a
pause; running watched; stopped since, untold; ended by itself; killed at its stop; an evaluation held; left running by `drhook_stop`.

## What came out

No call lost the debugger, gave a null reference, or raised an anomaly, on either runtime. Five answers were wrong or said too little:

| State | Tool | It said | It says now |
|---|---|---|---|
| killed at its stop | `drhook_snapshot` | held at a stop, continue it | the process is not running |
| at a pause | `drhook_locals`, `drhook_expand` | "variables inspected", with none | a Pause stop names no thread, and the ways on |
| stopped since, untold | `drhook_locals` | the variables | also that the target has stopped, how, and the frame |
| any stop | `drhook_expand` | "null reference, primitive, or unresolved path" | which of them; a wrong name is an error with the names there are |
| an evaluation held | `drhook_continue`, after its 2 minutes | the target runs on | also that the evaluation has not ended |

`drhook_locals` names the variables' frame at every stop.

`AnswersTest` holds the first four, `EndedTargetTest` the ended states.

## Not covered

- Attached targets: every session here was launched, but for the one that `drhook_attach` starts from the state "left running".
- Two calls at once. drhook-mcp runs a session's requests one at a time.
- `drhook_capture_visual` with a program it can capture.
- A lost debugger: its state is ADR-016 6.8's, tested by `WorkerTest`.

Records, after the fixes: [`145-every-tool-in-every-state/`](145-every-tool-in-every-state/). On all three machines no worker was lost, and no
answer was a null reference or a raw error code.
