# Finding 172 — on Windows a pause sent before the attach is answered can cost the session its first breakpoint, and taking that breakpoint away crashes the program

**Status:** cause found and mended 2026-12-27. The weak spot is in .NET's debugger library, on Windows; DrHook no longer reaches it. No released version's `drhook_attach` did: up to
1.10.3 it waited 5 s before its pause, and since 1.11.0 it holds the program at the attach and sends none. A program that uses the engine itself could, as our own tests and probes did.

## What was seen

CI 52099410564, Windows arm64, `UnfinishedStepTest.AnAttachedTarget_…`: attach, pause, a breakpoint in a loop that runs, resume, and no stop in 20 s.

Probe 163 repeats the sequence. omega-windows (.NET 11.0.1 in the debugger, 4 cores, three at once with two busy threads beside), 300 s:

| | Rounds | Not hit |
|---|---|---|
| the first breakpoint after an attach | 694 | **4**: 2 of 478 with the target on .NET 10.0.16, 2 of 216 on 11.0.1 |
| the nine after it in the same session | 6,200 | 0 |

In all four the target ran on past the line, a pause was answered, and a resume with the same breakpoint gave no hit either. DrHook had it as bound. When the probe took the breakpoint
away and set it again the target crashed, four of four (0xC0000005 in coreclr.dll). omega (macOS arm64): 0 of 111 first rounds.

## Why

Read in .NET's source at v11.0.1. On Windows the debugger library (mscordbi) and the program share **one** buffer for requests, and two events: "a request is there" and "read, or answered".
The library waits for the second event after every request but one. The attach message is sent without waiting (`SendAttachProcessWorkItem::Do`).

1. DrHook's engine attached, and a caller asked for a pause at once. The pause was written into the buffer before the program had read the attach message, so that message was gone.
2. The program's debugger thread had been woken for the attach and now found the pause. The first event was set twice, so it could read the pause **twice**, and it said "read" twice.
3. The second "read" was left over. The next request that wants an answer is the first breakpoint. The library found its "answer" waiting, and read its own request back: no error, and
   breakpoint number 0.
4. The program had set the breakpoint under its real number. A hit with a number the library does not know is passed over, with no callback. Taking the breakpoint away asks the program
   to delete breakpoint 0, which is a null pointer: the crash.

Linux and macOS send requests one after another over a pipe, so nothing is written over.

A detach already waited for the attach's answer (finding 110). A pause did not. Microsoft documents that most of the interface's methods are not ready before that answer, the `CreateProcess`
callback ([documentation](https://github.com/dotnet/docs/blob/main/docs/core/unmanaged-api/debugging/icordebug/icordebugmanagedcallback-createprocess-method.md)).

## How it was shown

Only the attach message starts the runtime's canary thread, so a program without that thread never got the message. Probe 164 looks for it, and counts how many of the two events are set
before the breakpoint. omega-windows, both runtimes:

| | Sessions | Attach message lost | First breakpoint not hit |
|---|---|---|---|
| no forced delay, 20 sessions for each debugger process | 1,280 | 30 | **2**, both with an event left over beforehand |
| no forced delay, a fresh debugger process each | 1,185 | 0 | 0 |
| the program's debugger thread held off in pulses, 20 for each | 420 | 193 | **2**, both with an event left over beforehand |
| the same, a fresh debugger process each | 71 | 7 | 0 |
| the same, the pause asked only after the answer | 68 | 0 | 0 |
| the same, held at the attach as `drhook_attach` does | 70 | 0 | 0 |
| a second reading of the pause made by hand, a fresh debugger process each | 6 | | **6**, all with an event left over beforehand |

In every session of these that hit, no event was left over. The misses were as probe 163's: bound, never hit, and most of the programs crashed when the breakpoint was taken away
(0xC0000005).

**An event left over does not always cost the breakpoint.** The library signals its request and only then waits for "read, or answered". A program that has answered by then sets an event that
is set already: two signals are one, and the answer read back is the right one. The second reading made by hand, omega-windows, 20 sessions for each debugger process:

| | Sessions | An event left over once the breakpoint was set |
|---|---|---|
| not hit | 100 | 1, in every one |
| hit | 20 | none, in every one |

**A debugger process that has had sessions before loses the message more easily, and is not the cause.** A fresh one lost it only when the program's thread was held off. Likely DrHook's own
code is compiled by the second session, so its pause comes sooner; that is not measured.

## What DrHook does now

A pause asked before the attach is answered is not sent. The answer halts the program, and DrHook holds it there, as `drhook_attach` does, and tells it as the pause
(`CallbackPump`). A program that ends before it has answered is told as ended.

The same runs with it, omega-windows, 20 sessions for each debugger process:

| | Sessions | Attach message lost | First breakpoint not hit |
|---|---|---|---|
| no forced delay | 420 | 0 | 0 |
| the program's debugger thread held off in pulses | 360 | 0 | 0 |

GitHub's Windows machines with it, the program's debugger thread held off in pulses, 20 sessions for each debugger process (run 52113582492). Nothing was lost and nothing missed; the second
reading made by hand shows that x64 has the same weak spot:

| | Windows x64 | Windows arm64 |
|---|---|---|
| a pause at once | 0 of 420 not hit | 0 of 420 not hit |
| a pause after the answer | 0 of 420 | 0 of 480 |
| held at the attach | 0 of 420 | 0 of 480 |
| a second reading made by hand | 54 of 60 | 53 of 60 |

DrHook's suites on omega, omega-ubuntu and omega-windows, with the debugged programs on .NET 10 and on .NET 11: none failed.

## Not shown

- Why the pause after a miss had no answer in 20 s in one forced session on each of GitHub's machines. In 120 on omega-windows there was none.
- That the CI failure is this one, and probe 150's breakpoint that was run past (finding 154). Both were the first breakpoint after an attach and a pause, on the same platform.
- What makes the program read the pause twice in the rare natural case: read from the source as the moment between waking and reading, not timed.
