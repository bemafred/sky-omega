# Finding 176 — while DrHook evaluates, the program's other threads run

**Status:** mended on `develop` 2026-12-31 by ADR-023, in no release yet; seen 2026-12-27. In every release since 1.11.0; before that, a stop of another thread ended the evaluation as a failed one. A prototype mends it, and
[ADR-023](../../../docs/adrs/drhook/ADR-023-an-evaluation-runs-alone.md), Accepted 2026-12-31, is to build it.

## What was seen

A breakpoint's condition or log message can call code of the program: `work.Number >= 0` runs the getter of `Number`. The program has to run for that, and DrHook lets all of its threads run.

**Hits are missed.** Probe 171: 8 threads come to one line 25 times each (10 times in the last three cases), and the condition is true once for each thread. On omega, develop at `b82c580b`:

| The condition | Hits judged, of 200 | Stopped for, of 8 threads |
|---|---|---|
| reads locals only | 200 | 8 |
| calls a plain getter | 35 to 40 | 2 or 3 |
| waits for a task | 22 to 28 | 0 to 2 |
| takes a lock that other threads hold now and then | 20 to 33 | 0 |
| collects garbage | 26 to 36 | 0 to 2 |
| needs a thread of the pool, of 80 hits | 12 to 14 | 1 |
| the same, with every thread of the pool at the breakpoint, of 80 hits | 8 to 10 | 0 to 2 |
| waits for the finalizers, of 80 hits | 9 to 12 | 1 |

Two runs on each of .NET 10.0.16 and 11.0.1, on 2026-12-27 and 2026-12-30. The code that evaluates has not changed since `b82c580b`.

The other hits came while an evaluation ran. DrHook continues from such stops and counts them in the reply's `passedOver` ([ADR-020](../../../docs/adrs/drhook/ADR-020-an-evaluation-the-target-does-not-return-from.md),
decision 7). They are told, but not judged: a breakpoint whose condition was true for them did not stop.

**A step ends elsewhere.** Probe 170 steps one of 30 threads through a loop while the others come to a breakpoint with such a condition. The step ends on its own thread during an evaluation, the
thread runs on until the evaluation is over, and the stop is told where the thread is by then: in `Thread.Sleep`, or some lines on. 12 of 12 runs went wrong, on .NET 10.0.16 and 11.0.1. With a
condition that reads locals only, 6 of 6 were right.

## Why so many

With several threads, halting takes up to 20 ms or so, and in that time the others come to the breakpoint too. Their hits already wait in .NET's queue when the evaluation begins, and are told first.
So it is not the time an evaluation takes that costs the hits.

## What .NET expects of a debugger

`Debugger.NotifyOfCrossThreadDependency` (`Debugger.cs`, the same in v10.0.16 and v11.0.1):

> For example, performing a funceval normally requires freezing all threads but the one performing the funceval. If the funceval requires execution on more than one thread, as might occur in
> remoting scenarios, the funceval will block. This notification will apprise the debugger that it will need to slip a thread or abort the funceval in such a situation.

.NET's library calls it before a wait for a contended `Lock` and for a task, and in the async builders. DrHook did not ask for the notification and froze no thread. ADR-020 looked at evaluations that do
not come back, and did not see this.

## Meanwhile, in a release without ADR-023

In a program where several threads come to the line, give a breakpoint a condition that reads variables and fields. Such a condition runs no code of the program, and sees every hit. When a reply has
`passedOver`, hits were missed.
