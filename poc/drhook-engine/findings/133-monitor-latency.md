# Finding 133 — a collection's events are there within 300 ms of a stop, if the reader does not hold them back

**Status:** OBSERVED — on omega (macOS 27.0.1 arm64, .NET 10.0.16, 18 cores), omega-ubuntu (.NET 10.0.14) and
omega-windows (.NET 10.0.16), both arm64 with 4 cores, 2026-12-21.

## The question

ADR-019 has every reply summarize the target's collections since the reply before. The runtime sends an EventPipe
session's events in batches. When a stop comes just after a collection, are its events there, or would the reply report
none?

## First answer, and why it was wrong

A first version of the probe read the session with TraceEvent, as probes 130 to 132 do. At a stop just after collection n
it had the end of collection n in 1 of 40 stops, though it waited 2 s with the target held. That looked as if the runtime
sends nothing while a debugger holds the target.

A log of what arrived said otherwise. About 100 ms after each stop a batch came, with all of collection n-1 and the first
event of collection n; the rest of n came with the next batch, after the next stop. The two sources explain it:

- **The runtime** (`ep-session.c`, `streaming_thread`) writes everything it has, sleeps 100 ms, and does so again. The
  thread is not in managed code, so a debugger's stop does not halt it.
- **TraceEvent** (`EventCache.cs`) sorts the events of several threads. The runtime marks the events before which nothing
  older can still come, and TraceEvent passes events on up to the last marked one. The newest stay until a later
  event comes. At a stop none does.

So the events had arrived, and the reader kept the last ones back. The engine now has a reader of its own,
`NettraceReader`, which gives each block's events as it is read; the monitor sorts them (`GcMonitor`).

## Observed, with the engine's monitor

`133-monitor-latency-smoke.cs [beats]`, with `133-monitor-latency-target.cs`: 300 collections, each just before a
breakpoint, on each system, all three measuring at the same time.

| | omega (macOS arm64) | omega-ubuntu (Linux arm64) | omega-windows (Windows arm64) |
|---|---|---|---|
| Collections there while the target was held | 300 of 300 | 300 of 300 | 300 of 300 |
| After the stop: median, most | 79, 85 ms | 78, 85 ms | 105, 249 ms |
| Counted at a wrong stop | 0 | 0 | 0 |

- **On Windows the batches come later and less evenly.** A log of 300 arrivals there, with the host otherwise idle, had them
  up to 142 ms after the stop, and up to 182 ms between two batches. Each batch was whole. The runtime's sleep of
  100 ms runs longer there, where the timer ticks every 15.6 ms. The probe asks every millisecond, which on
  Windows is a tick too, so its own times are up to that much longer.
- **`GcMonitor.BatchArrival`, how long after a stop a reply waits, is 300 ms.** It was first 130 ms, set from omega alone.
  `GcMonitorTest` then failed on omega-windows, where 6 of 40 collections came later than that. These 900 stops ran with
  250 ms, and the latest was 1 ms inside it.
- With a new thread beside each collection (finding 129) most collections were delayed by the debugger on every system,
  and the monitor told of the wait while it lasted when it was longer than a batch.

## Records

`133-monitor-latency/omega-traceevent-events.txt`: what arrived around the first five stops, read with TraceEvent.
`133-monitor-latency/omega.txt`, `omega-ubuntu.txt`, `omega-windows.txt`: the probe with the engine's monitor, 300 stops.
`133-monitor-latency/omega-windows-arrivals.txt`: each batch's arrival on omega-windows, 300 stops, from scratch commit
235bac3, whose monitor prints them.
