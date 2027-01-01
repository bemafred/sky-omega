# Limit: on Windows arm64 .NET can leave a thread of the target where there is no instruction, and the session is lost

**Status:**        **Triggered** on GitHub's Windows arm64 runner; not met on omega-windows
**Surfaced:**      2026-12-31, by probe 183 on GitHub's Windows arm64 runner; read from a dump on 2027-01-01 ([finding 180](../../poc/drhook-engine/findings/180-a-target-that-does-not-halt-for-an-evaluation.md)).
**Last reviewed:** 2027-01-01
**Promotes to:**   A look at this again when .NET has a fix for [dotnet/runtime issue 139968](https://github.com/dotnet/runtime/issues/139968), which is about the same place in .NET: then the tests say whether the fault is gone, and what is built around it can go. Or sooner, when a debugging session of ours meets it on a machine of our own, or when a run's count of tests that end by it grows.

## Description

A thread that runs on from a breakpoint first runs the one instruction the breakpoint replaced, from a copy in a side buffer of .NET's, and the processor's single step brings it back. On Windows arm64 .NET leans on the processor for that step. When the step does not come, the thread runs on into the word after the copy, which is no instruction; .NET ignores the exception it raises there, and the thread raises it again, for ever. The thread never reaches a place where .NET can halt it. So the target can neither halt nor end, and .NET answers no request of a debugger that needs its halt.

It is .NET's, and not the program's or DrHook's: no thread of the target is held by DrHook when it happens. What takes the single step away is not read. The place in .NET is the one of finding 177 and dotnet/runtime issue 139968, with another ending: there .NET's halting signal met a thread at that place and the target died of a fatal error (omega-windows, Windows build 26300); here the thread runs for ever (GitHub's runner, build 26200).

We know no way for DrHook to keep a thread out of that buffer: the pass over a breakpoint is .NET's own, on every platform, and we know nothing in the debugging interface that replaces it. That is a reading of the interface, not a probe's result.

## Trigger condition

Windows arm64, and a target whose threads run on from a breakpoint: every continue and every step from one, and every hit of a breakpoint whose condition is false or whose log message is written. The more passes, and the more often the target is halted meanwhile, the likelier: it was met where eight threads pass one breakpoint 3,200 times while its condition is evaluated at each pass (probe 183). That the halts bear on it is an inference from finding 177, not a measurement.

## Measured

- Probe 183 on GitHub's Windows arm64 runner, target on .NET 10.0.16: about one session in twenty in one run, one in a hundred in another (run 53098146765, whose dump was read), none in a third (run 53097469107), one round in 50 in a fourth (run 53117620787; none of 50 on .NET 11.0.1 there).
- DrHook proving 53177900358, 2027-01-01, GitHub's Windows arm64 runner: the thread was named in 12 of 33 passes of the proving tests with targets on .NET 10 and in 11 of 41 with targets on .NET 11.0.1. So .NET 11 has it too, and in these tests it is common there.
- None on GitHub's other five runners, and none in this form on omega-windows.
- Build and test 53097458895, Windows arm64: `EvaluationRunsAloneTest`'s first test had no stop and no end in 30 s. It is the same picture; there is no dump of it, so it is not shown to be the same.
- Build and test 53117620785, Windows arm64, targets on .NET 11.0.1: a step among eight threads told no end in 60 s, and the target then did not halt for a pause in 20 s. The same picture again, and the first on .NET 11; the test did not yet ask the session to look, so it is not shown to be the same. It asks now, before the pause and after it.

## Current state

DrHook tells it, and ends the session (ADR-023, decisions 8 and 9):

- It reads the operating system's record of the target's threads, with nothing asked of .NET and no measure of time: a thread that stands at a word that is no instruction, in memory of no module, where it has raised "illegal instruction" already (`ThreadAtNoInstruction`).
- It looks when a halt for an evaluation is not answered in 15 s, when `drhook_pause` has no answer, and when a launch, an attach, a continue or a step has had no stop in the time it waits. The result is `debuggerLost` with `threadAtNoInstruction`; a target DrHook launched is ended through the operating system, and the next session works.
- The tests in which eight threads pass one breakpoint, 200 to 3,200 times (`EvaluationRunsAloneTest`), end as **inconclusive** when the session names this thread, with a message that begins "Known cause, not DrHook's to mend (finding 180)". Nothing else ends so: no stop with no such thread, and a loss by any other cause, fail. Checked on omega-windows with a stand-in: two tests that met it ended inconclusive, and four that lost the target to a frozen thread failed.
- The reading is tested with a stand-in (the flawed target's getter `Work.RunsWhereNoInstructionIs`, probe 184), and it has named the thread on GitHub's runner itself, where .NET brings the state about: probe run 53117620787, one round of 50, with no evaluation under way; the dump has that thread at a side buffer + 4 with 19.7 s of kernel time.

The session is lost all the same: what the user was looking at is gone, and the program has to be started again.

## Candidate mitigations

1. **A fix in .NET.** `DebuggerPatchSkip::TriggerExceptionHook` on Windows arm64 ignores every exception that is not the single step; the thread is then never taken out of the buffer. Not ours to make.
2. **Halting less readily on Windows arm64**, if the halts are shown to bear on how often it is met (ADR-023, open question 7). Not measured.
3. **Taking the thread out of the buffer from outside**: setting its program counter back to the instruction after the breakpoint. The thread's registers are .NET's to restore, and .NET's own record of the pass would stay behind. Not looked at further; it would be writing into a target on an inference.

## References

- [Finding 180](../../poc/drhook-engine/findings/180-a-target-that-does-not-halt-for-an-evaluation.md), [finding 177](../../poc/drhook-engine/findings/177-a-step-among-threads-ends-the-program.md)
- [ADR-023](../adrs/drhook/ADR-023-an-evaluation-runs-alone.md), decisions 8 and 9, open question 7
- Probes 183 and 184 (`poc/drhook-engine/`)
