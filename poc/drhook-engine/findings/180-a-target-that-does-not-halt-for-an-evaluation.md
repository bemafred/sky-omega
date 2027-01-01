# Finding 180: a target that does not halt for an evaluation

**2026-12-31, cause read 2027-01-01. Mended in DrHook. In the target one thread runs for ever inside .NET's pass over a breakpoint, the
place of [finding 177](177-a-step-among-threads-ends-the-program.md); what takes the processor's single-step flag away there is not read.**

## What was seen

On GitHub's Windows arm64 runner a test of a step beside a conditional breakpoint told no end:

- Build and test 52976365835: no stop within 60 s.
- Build and test 52989088502: the test met its limit of 120 s with nothing told.
- Build and test 53005239758, the same source one commit later: passed.

Probe 183 runs that test's sequence, a session a round, 25 rounds a case, with a watchdog that prints the probe's own stacks when a
call does not return. Run 53005238500, on `cefedf37`:

| Runner | Rounds as expected |
|---|---|
| Linux arm64, Linux x64, macOS arm64, macOS x64, Windows x64 | 100 of 100 each |
| Windows arm64 (Windows 10.0.26200, 4 cores) | 71 of 75, and a sixteenth round of the last case that did not return |

On omega-windows (Windows 10.0.26300, 4 cores) 100 of 100, and the test 30 of 30 before that.

In four of the rounds a step told no end in 30 s. From 8 to 17 hits of the breakpoint had been judged since the step began, each with
its evaluation halted at once (the probe's setting) and the other threads let run; then nothing came, and the probe's own pause was not
answered in 20 s. In the fifth the wait for the step's end did not return in 60 s, and the watchdog's stacks say where:

- the pump's worker stood in `ICorDebugController.Stop`, called for the session's own halt of an evaluation;
- the caller stood in `ICorDebugEval.Abort`, under `DebugSession.Unreturned`, under the evaluation of the breakpoint's condition.

## What DrHook did wrong

The session's halt of an evaluation waited 5 s for the target to halt. With no answer it went on as if the target ran: it took the
evaluation for one that had not returned, waited another 5 s, and asked .NET to abort it. `Stop` waits for the target without a limit of
its own, and the abort waited behind it. So one unanswered request became a call that never returned.

In drhook-mcp the worker's supervisor ended this after 45 s (`workerDiscarded`, "its debugger work had run for 34.8 s"), with no word of
the cause. A session in the caller's own process, as in a test or a probe, stood for ever.

## The mend

A target that has not halted within 15 s of the session's request is lost (`DebugSession.HaltAnswerBound`; the time a detach gives the
same request, finding 146). The stop is `debuggerLost` with `HaltNotAnswered`, nothing more is asked of .NET, a launched target is ended
through the operating system, and the anomaly `HaltNotAnswered` says whether the worker stood inside `Stop` or had not come to the
request. ADR-023, decision 8.

`FrozenTargetTest.ATargetThatDoesNotHaltWhileABreakpointsConditionIsEvaluated_EndsTheSession_AndSaysWhy_AndTheNextSessionWorks` brings it
about: the flawed target's getter `Work.Freezes` holds its own process, so the evaluation is under way when the target stops answering.
Against the engine as it was the test fails after 45 s with the discarded worker; with the mend the session ends after 15 s and says why.
A target frozen from outside before the evaluation does not show it: the request that starts the evaluation waits then, which is another
gap (see below).

**Added 2027-01-01, after the dump below was read: DrHook names the thread.** Probe 184 showed that the state can be read from outside
the target with nothing asked of .NET, and without a measure of time: a thread whose program counter stands at a word that is no
instruction, in memory of no module, with the record of an illegal-instruction exception at that address under its stack pointer
(`ThreadAtNoInstruction`, Windows arm64). The flawed target's getter `Work.RunsWhereNoInstructionIs` brings the state about on any Windows
arm64 machine: a zeroed executable page, a handler of its own that answers each illegal instruction with "go on", and a call with no
transition, so that the runtime takes the thread to be in managed code. On omega-windows the session then ends as on the runner, and of 40
readings of the thread 37 had all three marks; DrHook reads each thread up to three times. A healthy program is not disturbed by the
looking and not mistaken: with 8 threads passing one breakpoint 25 times each and a look without a pause beside them, 20 runs on
omega-windows (10 on .NET 10.0.16, 10 on 11.0.1) had 11,982 looks that read the threads, each run ended with its 200 hits judged, and no
thread was taken for one at no instruction. ADR-023, decision 9:

- When the halt for an evaluation is not answered, the loss carries the thread, and the reply names it in place of "why is not known".
- When `drhook_pause` has no answer in its 10 s, and when a launch, an attach, a continue or a step has had no stop in its 2 minutes,
  DrHook looks, and a thread found ends the session as a lost debugger with the cause `ThreadAtNoInstruction`.
- A session driven directly asks for the look (`DebugSession.LookForAThreadAtNoInstruction`); a wait by itself still says only that no
  stop came.

`ThreadAtNoInstructionTest` has the three ways. With the reading made to find nothing, all three fail: the first has no stop in 60 s, the
second's reply has no thread, and the third's pause "timed out".

**The tests that can meet it end as inconclusive by that cause, and by no other** (decided 2027-01-01). `EvaluationRunsAloneTest`'s three
tests have eight threads pass one breakpoint, 200 to 3,200 times. At each wait for a stop they take a loss that carries the thread, or ask the
session to look when no stop came, and end with `Assert.Inconclusive` and the session's own words. No stop with no such thread, and a loss
by another cause, fail as before. Checked on omega-windows with the tests changed for the purpose: the first with the stand-in getter as its
condition and the second started as `at-no-instruction` ended inconclusive with the thread named, and the third's four rows, with a getter
that freezes its thread (a halt that is not answered, and no thread at no instruction), failed. The limit is in the register:
[a thread left at no instruction](../../../docs/limits/drhook-a-thread-left-at-no-instruction-on-windows-arm64.md).

**Seen on the runner itself, 2027-01-01** (probe run 53117620787, the first with the look). On GitHub's Windows arm64 runner, target on
.NET 10.0.16, one round of 50 told no end of its second step in 30 s, with no evaluation under way, and the session's look named thread
5732 at `0x1D4E7C02084`. The dump of that target has the same thread, `laps 0`, with 19.7 s of kernel time and 1.2 s of user time, its
program counter at that address (a side buffer + 4, as in the first dump), and no thread with a suspend count. So the three marks hold for
the state .NET itself brings about, and a target that goes silent with no evaluation under way can be this fault too. On .NET 11.0.1 none
of 50 rounds met it in that run.

Not shown on .NET 11: in Build and test 53117620785, on the same runner with targets on .NET 11.0.1, `EvaluationRunsAloneTest`'s step
among eight threads told no end in 60 s and the target then did not halt for a pause in 20 s, with no anomaly. The test of that commit did
not ask the session to look. It asks now, so the next such run names the thread or fails saying that none was read.

**It is on .NET 11 as well** (DrHook proving 53177900358, 2027-01-01, GitHub's Windows arm64 runner; the run was cancelled, and this is
counted from its logs). The proving tests ran over and over, and the session named the thread in 11 of 41 passes with targets on .NET 11.0.1
and in 12 of 33 with targets on .NET 10: no more than once in a pass. Two tests met it, both with eight threads at a breakpoint whose condition
runs code: `AConditionThatCallsAGetter…` 18 times and `AConditionThatWaitsForATask…` 5 times. The step test
did not meet it in those 74 passes, though it had in Build and test 53156654933. Every other ending in the 74 passes was a pass.

## What the target was doing (read from a dump, 2027-01-01)

With the mend pushed (`68f5fb92`), probe 183 ran twice on GitHub's runners. Run 53097469107: all six runners 100 of 100 rounds. Run
53098146765: five runners 100 of 100; on Windows arm64, round 1 of the step made of breakpoints on .NET 10.0.16 did not halt for an
evaluation. The session ended by the mend after 15 s, said why, and the probe wrote a dump of the target (113 MB, all memory) and of its
own process before it ended the target. The other 99 rounds there were right.

Read from the two dumps, with lldb on omega for threads, registers and memory, Microsoft's public symbols for the names, and .NET's
source at v10.0.16:

1. **One thread runs; nothing holds the others.** No thread of the target has a suspend count. Seven of the eight lap threads have
   each used at most 30 ms of processor time and wait in `Thread::WaitSuspendEventsHelper` under `Thread::RareDisablePreemptiveGC`,
   the place .NET parks a thread for the debugger, and so does the main thread. The eighth, `laps 7`, has used 10.6 s in the kernel
   and 1.0 s in user mode.
2. **That thread stands in .NET's side buffer, past its one instruction.** Its program counter is `0x1fb69c020a4`, in no module. The
   word before it, at `…20a0`, is `ldr w0, [x29, #0x2c]`, a copy of an instruction of the lap method; the word at `…20a4` is zero,
   which is no instruction. This is the buffer from which .NET runs the one instruction under a breakpoint when a thread passes it
   (`DebuggerPatchSkip`, finding 177's step 2).
3. **It raises "illegal instruction" there, again and again.** On its stack lies the record of exception `0xC000001D` at `…20a4`, and
   under it the path through `CLRVectoredExceptionHandlerShim`, `Debugger::FirstChanceNativeException`,
   `DebuggerController::DispatchNativeException` and `DispatchExceptionHook`. In the probe's process the thread of .NET's debugger
   library that receives Windows' debug events (`CordbWin32EventThread`) has used 3.5 s, more than any other thread there: each of these exceptions goes through it.
4. **.NET takes each one as its own and lets the thread go on where it stands.** On Windows arm64
   `DebuggerPatchSkip::TriggerExceptionHook` answers every exception that is not a single step with "ignore"
   (`if (!IsSingleStep(exception->ExceptionCode)) return TPR_IGNORE_AND_STOP;`, `controller.cpp` 4883 to 4887 at v10.0.16). The thread
   goes on at the same address, and the same exception comes. Nothing ends this.
5. **The single step that should have taken it back did not come.** A copy of the thread's context deeper on its stack has the
   program counter at the buffer's first word and the processor's single-step flag set (`Cpsr` `0x60201040`): .NET had set the pass up
   rightly. The context of the exception has the flag clear and the program counter one instruction on. The instruction ran, and no
   single-step exception followed it.
6. **So the program cannot halt.** The thread runs .NET-managed code as far as the runtime knows, and never comes to a place where it
   can be stopped; the runtime waits for it without a limit, and so does `ICorDebugController::Stop` in the debugger. In the probe's
   process the pump's worker waits in `CordbProcess::StopInternal`, and the thread that receives the debug events waits for the next.

## What is not known

- **What takes the single-step flag away.** Finding 177 has this place on omega-windows with another end: .NET's own signal to halt
  a thread (a special APC) reaches it at the buffer's first word, the step fires inside Windows, and the program dies of a fatal error.
  Here the same stack holds what is left of an APC's dispatch at that depth (`RtlDispatchAPC`), but the APC's own record is
  overwritten by the exceptions that came after, so that it met the thread at that word is not read. Each of DrHook's halts makes
  .NET send that signal to every thread, and probe 183 halts at once after it lets the program run, when the threads that stood at the
  breakpoint begin their pass.
- **Why the end differs between the two machines.** omega-windows (build 26300, Parallels) has shown the fatal error and never this;
  the runner (build 26200, Azure) has shown this. No fatal error was seen in the runner's rounds.
- **Whether the four silent rounds of the first run, and Build and test 53097458895, are this.** In that run on `68f5fb92` the Windows
  arm64 job failed in `EvaluationRunsAloneTest.AConditionThatCallsAGetter_JudgesEveryHitOfEveryThread_AndNothingElseRuns`: after the
  eighth stop the target gave no stop and no end in 30 s, with no evaluation under way. A thread that runs for ever gives that picture
  too. There is no dump of those.

**DrHook's part.** DrHook freezes no thread of this program at that moment and holds nothing: ADR-023's freezing of the other threads
is not what keeps it from halting. What DrHook does is halt often and soon, which is when .NET's signal can meet a thread in its pass.
That is permitted use of the debugger's interface; a user's pause does the same.

## Still open in DrHook

- A target that goes silent for another cause, with no evaluation under way, is still told as "no stop within the wait", which is true,
  and the session's end then costs the detach's 15 s.
- The count of such tests in a run's summary on GitHub is not built: the run's output has them, each with "Known cause, not DrHook's to
  mend" at the head of its message.
- Other requests to .NET that wait for the target have no limit either: the one that starts an evaluation, for a target that is held
  before it (seen when this finding's test first froze its target from outside: `workerDiscarded` after 30 s).
- Whether DrHook can keep a thread out of .NET's pass over a breakpoint on Windows arm64 is not looked into.
- The dumps are the artifact `dumps/` of probe run 53098146765 (Windows arm64), kept on omega under `~/diag/p183/run-53098146765/`.
