# Finding 130 — an EventPipe session of GC events shortens finding 129's stall; an open session does not

**Status:** OBSERVED — on omega (macOS 27.0.1 arm64, .NET 10.0.16, 18 cores), 2026-12-21. Corrected the same day: this
finding first said that the GC events keep the stall away, from the 3 runs below. In probe 131's 50 launches with such a
session, 5 had a beat over 1 s, the longest 2.1 s ([finding 131](131-monitor-at-launch.md)). So they shorten the
stall, on omega from tens of seconds to about 2 s at most; they do not end it. Why they shorten it is not established. What DrHook does about it is Martin's decision.

## The question

Finding 129: a debugged target that starts a thread as it collects stalls on omega for seconds to tens of seconds,
under DrHook and under Rider alike. Rider with its Monitoring on did not stall: it starts the target through a
diagnostic port. Nor did DrHook with a `dotnet-trace` session of GC events opened before the beats. Is it the GC events
that keep the stall away, or an open session? A mitigation in DrHook would have to be one or the other.

## The probe

`130-eventpipe-session-smoke.cs [runs] [beats] [case]`, with probe 129's target, "none yes 30" (a new thread each
beat, no spinner). The target waits at a go-file before its first beat. Six cases:
- Under DrHook (`DebugSession`, no breakpoint after the launch's hold):
  - with no session;
  - with a session of GC events (`Microsoft-Windows-DotNETRuntime`, keyword `0x1`, informational);
  - with a session of exception events only (keyword `0x8000`; open, and writing nothing, as the target throws none);
  - with the `System.Runtime` event counters once a second.
- With no debugger:
  - with the session of GC events;
  - with none.

The session is opened with DrHook's `DiagnosticsClient` before the go-file is made, and read on a thread of its own,
which counts the runtime's GC events by id (1 GCStart, 9 GCSuspendEEBegin, 8 GCSuspendEEEnd, 7 GCRestartEEBegin). A
restart between a suspension's begin and its end is the runtime backing off.

Its hypothesis, written before the run: the GC events keep the stall away, not the open session. Each back-off writes
events, so the retries slow enough for the new thread to get through. So the session of GC events gives no stall; the
session of exception events and the counters stall as no session does. With no debugger no case stalls, and the GC
events cost no beat over 10 ms.

## Observed, 3 runs of 30 beats a case

| Case | Runs that stalled | Longest beats | Back-off restarts |
|---|---|---|---|
| Debugger, no session | 3 of 3 | 22.1 s, 47.3 s (killed at 60 s, 24 beats), 2.3 s | — |
| Debugger, GC events | 0 of 3 | 335, 146, 976 ms | 7,210, 1,807, 12,645; up to 9,068 in one suspension |
| Debugger, exception events only | 3 of 3 | 23.1 s (killed at 60 s, 13 beats), 15.6 s, 14.1 s | — |
| Debugger, event counters | 3 of 3 | 8.7 s, 12.4 s (killed at 60 s, 26 beats), 7.1 s | — |
| No debugger, GC events | 0 of 3 | 3.4, 3.3, 3.4 ms | 0 |
| No debugger, no session | 0 of 3 | 2.0, 2.0, 2.2 ms | — |

A run stalled when a beat took over 1 s or beats were missing. The hypothesis held:

- With the session of GC events no beat of these 3 runs took over 1 s, as with the dotnet-trace session (finding 129).
  Later runs had some, up to 2.1 s (finding 131). It did not take the wait away: every collection still backed off, 30 of 30 in each run. In each run the longest suspension the
  events show is the longest beat (334.0/334.7, 144.5/145.9, 974.7/975.7 ms). One run's longest beat was 976 ms, close
  to the line.
- A session that was open and wrote no GC events stalled as no session did, 3 of 3.
- The counters case is weaker than it looks. Its session delivered 1 event in about 16 s, not one a second, so it tested
  an open session, as the exception case did, and not the counters.
- Without a debugger nothing backed off, and the session of GC events cost about a millisecond a beat (3.4 ms against
  2.2 ms).

Two runs whose target was killed ended their session's stream mid-event (`FormatException: Read past end of stream`).
One `LateCallback` anomaly came at the dispose of a session whose target had been killed, as in finding 129.

## On the test runners (run 50810823834, 3 runs of 30 beats a case, .NET 10.0.16)

No case stalled on any runner (3 or 4 cores), as finding 129 led us to expect. Under a debugger, every runner's
collections backed off, as the session of GC events shows. On most runners the GC events shortened the longest wait:

| Runner | Debugger, no session | Debugger, GC events | Back-off restarts seen | No debugger, GC events / none |
|---|---|---|---|---|
| Linux arm64 (4 cores) | 97.5 ms | 10.9 ms | 16,918 | 3.2 / 3.3 ms |
| Linux x64 (4 cores) | 28.5 ms | 8.0 ms | 18,303 | 5.0 / 4.8 ms |
| macOS arm64 (3 cores) | 819.9 ms | 209.1 ms | 2,350 | 24.0 / 13.1 ms |
| macOS x64 (4 cores) | 318.5 ms | 340.4 ms | 3,399 | 102.8 / 131.8 ms |
| Windows arm64 (4 cores) | 63.3 ms | 2.4 ms | 1,758 | 1.8 / 1.5 ms |
| Windows x64 (4 cores) | 6.2 ms | 5.3 ms | 451 | 4.3 / 4.0 ms |

The open session without GC events (exception events only, or the counters) was no better than no session: up to
406.6 ms on macOS x64 and 935.6 ms on macOS arm64. So the back-off is on every platform. The GC events shortened it
clearly on four runners: both Linux runners, Windows arm64 and macOS arm64. Windows x64 waited little either way, and
on macOS x64 they did not shorten it. Only on omega does it last seconds.

## Why, as far as it is known

Finding 129's reading of the runtime's source:
- `ThreadSuspend::SuspendEE` restarts the runtime and tries again while a debugger is attached and a thread is counted
  at an unsafe place.
- A new thread at the runtime debugger's patch at its first managed code is counted there until its event is sent.

The events show that loop: thousands of restarts within one suspension. With GC events enabled, each restart writes a
GCRestartEEBegin and a GCRestartEEEnd. Not established: whether the time that takes is what lets the new thread through,
or whether enabling the keyword changes the path in some other way. Both fit the numbers.

## Not known

- Why the GC events end the back-off sooner (above).
- What Rider's Monitoring asks for through its diagnostic port. Its target's environment showed the port, and its runs
  did not stall; that it asks for GC events is a reading, not an observation.
- Why the GC events did not shorten the wait on the macOS x64 runner, as they did on the others; and whether the
  effect holds on other machines and runtime versions.
- How the event counters behave when they do flow; here they did not.

## Records

`130-eventpipe-session/omega.txt`: the six cases, 3 runs each, with each run's session counts.
`130-eventpipe-session/runner-50810823834-<platform>.txt`: the same on each test runner.
