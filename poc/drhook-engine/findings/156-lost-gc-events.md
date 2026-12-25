# Finding 156 — a target that collects fast loses GC events, and DrHook did not say so

Probe: `156-events-that-do-not-arrive.cs`. Two CI failures led to it: `GcMonitorTest` on Windows x64 (run 51544460796) counted 13
of a target's 20 collections, and `NettraceReaderTests` on macOS x64 (run 51724081541) read no collection's start of 5.

## What is shown

The runtime keeps events in a buffer until the next batch, 100 ms apart. When the buffer is full it drops events, and writes none
to say so; each thread's events are numbered, the dropped ones too, so a reader can tell by the gap. TraceEvent does. DrHook's
reader skipped the numbers.

Part "full", omega, .NET 11.0.1: a process collected generation 0 in a tight loop for 2 s, 18,768 times, with three sessions open.

| Buffer | Collections' starts read | Events lost |
|---|---|---|
| 1 MB | 332 | 350,322 |
| 4 MB, the monitor's until now | 1,270 | 332,545 |
| 64 MB | 18,771 (three as the sessions opened) | 0 |

On the VMs, both .NET 11.0.1: omega-windows kept 16,360 of 28,096 with 4 MB and all with 64 MB; omega-ubuntu 6,458 of 44,150 with 4 MB
and 33,661 with 64 MB, 199,467 events lost. So 64 MB can overflow too.

So a debug session's reply could tell of 1,270 collections where there were 18,768, with nothing to show that it was wrong.

## What was changed

- `NettraceReader` counts the lost events, from the numbers and from the sequence points, which show what was lost after the last
  event that came. In five runs with about 190,000 events written, those read and those counted lost together came within 30 of
  them and never above. TraceEvent counts up to 10 fewer: it begins a thread's count at the first of its events that came.
- A reply whose numbers lack events says so, in `metrics.gc.incomplete`.
- A trace that stops before the mark the runtime writes at its end is told of in the same field, in the reply at the target's end.
  The reader took it for an ordinary end. A target that is killed ends its trace so, and so does one whose last events do not
  come within 1 s.
- The monitor's buffer is 64 MB. The runtime takes the memory as events come and frees it once they are sent. It is not always
  enough: with three unit suites at once on omega, a process that monitored itself lost 119,515 and 112,025 events of a loop of
  10,000 collections, and said so.

## What is not shown

- **Windows x64's 13 of 20 was not reproduced.** The reply had 20,127 restarted suspensions within 32 ms of pauses. On omega the same
  target on .NET 10 had at most 8,020 in a run, on the VMs 3,585, and lost nothing, even with 1 MB. A full buffer fits, and so does a trace without its end; neither is
  proven. If it comes
  again the reply will say which.
- **macOS x64's failure has no known cause.** That a session's close overwrote the settings of one opened after it is ruled out by the
  runtime's source: one thread serves both (`ds-server.c`). Beside sessions like the snapshot's, opened and closed at random moments,
  0 of 514 sessions on omega lacked a start; alone, 0 of 646. The test now says which events came and how many were lost.
- **Sessions without starts do occur, and why is not known.** On GitHub's runners (run 51805198741) Linux x64 had 2 of 1,930 sessions with no start
  and 6 with some of the 5; macOS arm64 had 2 with some, macOS x64 and Linux arm64 one each. In the Linux x64 sessions the
  collections' other events were there (ends, suspensions, restarts), and no event was reported lost. It happened alone as well as beside
  snapshots, so it does not take two sessions at once. A reply would then count too few collections and not say so. On both
  Windows runners the probe ended early on finding 157's silence.
