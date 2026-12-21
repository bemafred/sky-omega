# Finding 132 — a session of GC events, opened first, lets an attach through; and every attach waits 5 s for a stop that never comes

**Status:** OBSERVED — on omega (macOS 27.0.1 arm64, .NET 10.0.16, 18 cores), omega-ubuntu (.NET 10.0.14) and
omega-windows (.NET 10.0.16), both arm64 with 4 cores, 2026-12-21.

## The question

ADR-019's question 2. A `drhook_attach` to a target that started threads as it collected failed on omega: no synchronized
stop came within 10 s (finding 129). Does the attach succeed when a session of GC events is opened before it?

## The probe

`132-monitor-at-attach-smoke.cs [runs] [seconds] [case]`, with `132-monitor-at-attach-target.cs`: a target that has run
beats (a thread, a collection) for a second when the probe attaches. The probe does what drhook-worker's attach does. It
waits 5 s for a stop, asks for a pause if none came, and waits 5 s more; then it sets a breakpoint on the beat and runs to
it. After that it lets the target run and detaches.

Hypothesis, written before the run: with no session some attaches get no stop, or a beat over 1 s comes while attached;
with the session first every attach reaches its breakpoint, and no beat takes over 1 s.

## Observed

| | Reached the breakpoint | Longest beat while attached | Runs with a beat over 1 s | Longest detach |
|---|---|---|---|---|
| omega, no session | 3 of 5 | 34.6 s | 5 of 5 | 24.8 s |
| omega, session first | **5 of 5** | 1.6 s | 2 of 5 | 0.3 s |
| omega-ubuntu, no session | 3 of 3 | 69 ms | 0 of 3 | 0.3 s |
| omega-ubuntu, session first | 3 of 3 | 13 ms | 0 of 3 | 0.3 s |
| omega-windows, no session | 3 of 3 | 92 ms | 0 of 3 | 0.4 s |
| omega-windows, session first | 3 of 3 | 105 ms | 0 of 3 | 0.4 s |

- **The session first lets the attach through** on omega, where without it 2 of 5 failed. It also ends the long detach:
  the detach needs the target synchronized, and a stalled one did not let it for up to 24.8 s.
- **It does not keep every beat under 1 s:** 1.1 and 1.6 s in 2 of 5. That half of the hypothesis is falsified, as
  finding 131 found for launches.
- Every target ran to its own end.

## Every attach waited 5 s

In all 22 attaches, on the three systems, no stop came by itself. Each waited the full 5 s, asked for a pause, and had its
stop 4 to 82 ms later where the target did not stall. `EngineSteppingSession.AttachAsync` waits so because "most targets
break on attach"; none of these did. So a `drhook_attach` to a running target takes 5 s more than it needs. Whether any
target gives a stop of its own, and which, is to be observed before the wait is changed.

Answered the same day by [finding 135](135-attach-first-stop.md): the wait is gone.

## Not known

- The beats after a detach: the targets' time was up before it.

## Records

`132-monitor-at-attach/omega.txt` (5 runs a case), `omega-ubuntu.txt` and `omega-windows.txt` (3 runs a case, at scratch
commit 5fa757e, whose probe 132 is this one).
