# Limit: a condition whose code needs a thread that stands at a stop still misses hits

**Status:**        Latent
**Surfaced:**      2026-12-28, by probe 171, while the prototype of [ADR-023](../adrs/drhook/ADR-023-an-evaluation-runs-alone.md) was measured.
**Last reviewed:** 2026-12-31 (ADR-023 accepted and built; Martin decided that this case stays as measured)
**Promotes to:**   A change of ADR-023's last resort, when a debugging session of ours meets the case, or when the thread pool's wait for a free thread can be told by an event and not by a time.

## Description

While a breakpoint's condition or log message runs code of the target, the target's other threads stand still, and a thread that comes to a stop of its own keeps that stop until its turn (ADR-023). So every hit is judged. When the evaluated code needs another thread, the others run, but a thread at a kept stop stays there.

The code can need exactly such a thread. The measured case is work on the thread pool: `Task.Run(async () => { await Task.Yield(); return 1; }).Result` in a getter, in a target whose pool threads are the ones that came to the breakpoint. The work has no thread to run on. DrHook waits a second for the evaluation to end, and then lets every thread run as its last resort. The stops of the threads that stood at the breakpoint are then passed over, not judged, and told in the reply's `passedOver`.

## Measured

Probe 171, 8 calls on the thread pool of four processors, 10 laps each, 80 hits, a condition that needs a thread of the pool. Hits judged:

| | develop before ADR-023 | with ADR-023's prototype | as built, 2026-12-31 |
|---|---|---|---|
| the calls give their thread back between laps | 12 to 14 | 47 to 64 | 57 to 63 |
| the calls keep their thread | 8 to 10 | 25 to 32 | 26 to 32 |

The last two columns are from macOS, Linux and Windows arm64, .NET 10.0.16 and 11.0.1.

Each hit that takes the last resort costs a second or more: a second beside the threads at their stops, counted from when the others began to run, and before that up to 200 ms alone where .NET does not tell of the wait.

## Trigger condition

All three: several threads pass the breakpoint; its condition or log message calls code that waits for work on another thread; and the threads that could do that work are the ones at the breakpoint. A getter that takes a lock, waits for a task that has a free thread, or collects garbage does not trigger it: there every hit is judged (200 of 200 in probe 171).

## Current state

- The reply says so each time: `othersRanForAnEvaluation` names the expression and that the threads at a stop ran too, and `passedOver` names the stops that were not judged.
- DRHOOK.md says which conditions are safe: one that reads variables and fields runs no code.
- The other way was looked at and not taken: to wait longer, for the pool to add a thread of its own. The pool adds one when it sees that its work does not go on, after a time nothing in the target tells. It would be a wait whose length is a guess.
