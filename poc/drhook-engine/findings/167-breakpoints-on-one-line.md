# Finding 167 — the breakpoints beside one whose condition calls code were lost

2026-12-26, omega. Found by the test of [finding 166](166-members-of-members-and-a-texts-methods.md).

Several breakpoints can stand on one line, as a logpoint beside a conditional one. The runtime gives each a hit of its own, the one set last first, and the others wait in mscordbi's queue.

When the first one's condition or log message called a getter, the target had to run for it, and the waiting hits came during that call. DrHook took them for stops of no concern to the evaluation (ADR-020 D7) and
passed them over:

| The breakpoint asked first | The others on the line, before |
|---|---|
| no call | judged |
| a call, and the condition false | **lost, and nothing was logged** |
| a call, and it stops | **lost** |

The silent loss is in 1.12.0 and the previews of 1.13.0, since `91355605` of 2026-12-22. By its code, DrHook before that ended the evaluation at the waiting hit as a failed one, so the first condition was a fault (read, not run).

## Now

A hit on the evaluation's own thread that comes before the evaluated code has begun belongs to the same stop. It is noted, and judged after the first: its condition, count and message. If any of them stops, that is one stop. A fault of any
is told, and does not keep the others from being judged.

That the code has not begun is read from the thread's frames: there is no evaluation frame among them. A breakpoint inside the getter has one below it and is passed over as before.

Still so: without a call, two that stop on one line stop twice, one after the other, at the same place. And an evaluation asked for by hand at a stop (`drhook_expand` with `evaluateDisplay`) passes over the hits that wait there. They are told in `passedOver`.
