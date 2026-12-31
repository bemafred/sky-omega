# Finding 180: a target that does not halt for an evaluation

**2026-12-31. Mended in DrHook; the cause in the target is not known.**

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

## What is not known

- **Why the target does not halt on that runner.** Nothing is known to hold it. Its own threads were not read: there is no dump of it.
- **Whether DrHook has a part in it.** ADR-023 freezes the other threads while an evaluation runs. A frozen thread that holds something
  the runtime needs in order to halt would give this picture. That is a thought, not a reading. The four silent rounds had no evaluation
  under way when the probe looked, and the target was silent there too.
- **Whether it ends by itself.** Finding 129's stall has taken up to 37 s. Here nothing came in 65 s.
- **Why only that machine.** The Windows build differs from omega-windows' (26200 against 26300); that is a difference, not a cause.

## Still open in DrHook

- A step or a continue whose target goes silent, with no evaluation under way, is told as "no stop within the wait", which is true, and
  the session's end then costs the detach's 15 s.
- Other requests to .NET that wait for the target have no limit either: the one that starts an evaluation, for a target that is held
  before it (seen when this finding's test first froze its target from outside: `workerDiscarded` after 30 s).
- The next step here: probe 183 dumps the target where a round goes silent, with the runtime's stress log on, as probe 181 did.
