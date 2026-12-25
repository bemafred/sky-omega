# Finding 158 — .NET 11 answers a trace session's open before the session is in force

Probe: `159-collections-without-a-start.cs`. It came from probe 156 on GitHub's runners and from CI run 51805200378 (Linux arm64), where
`NettraceReaderTests` read 4 starts of 5 collections, with every other event there and none reported lost.

## What is shown

omega, 50 to 80 s, 10 to 12 processes at once, each opening sessions of its own GC events and collecting 5 times in each:

| Collecting | .NET 11.0.1 | .NET 10.0.16 |
|---|---|---|
| at once after the open's answer | 7 of 4,430 sessions lacked a start | 0 of 376 |
| 20 ms after it | 0 of 4,419 | 0 of 374 |
| after the answer to a second request | 0 of 2,255 | 0 of 374 |

In all 7 it was the first collection alone, within 0.7 ms of the answer.

omega-ubuntu (4 cores, Microsoft's .NET 11.0.1), 80 s, 6 processes at once: 1,141 of 1,398 sessions at once after the answer lacked something, 0 of 1,397
20 ms after it, and 0 of 1,395 after a second answer. In 1,121 only the first collections lacked their start, from one of them to all five.
The other 20 had another pattern, or lacked an end as well; the probe does not tell which. On its .NET 10.0.16, none of 1,533 at once.

GitHub's runners, .NET 11.0.1, 4 minutes each (run 51811456333), sessions that lacked starts:

| | at once | 20 ms after | after a second answer |
|---|---|---|---|
| Linux x64 | 783 of 795 | 0 of 795 | 0 of 795 |
| Linux arm64 | 774 of 781 | 0 of 780 | 0 of 780 |
| Windows x64 | 755 of 757 | 0 of 757 | 0 of 757 |
| Windows arm64 | 518 of 729 | 0 of 729 | 0 of 728 |
| macOS x64 | 88 of 436 | 0 of 435 | 0 of 435 |
| macOS arm64 | 31 of 551 | 0 of 551 | 0 of 551 |

In every one only the first collections lacked their start.

## Why

Read in the source (`ds-eventpipe-protocol.c`, `eventpipe_protocol_helper_collect_tracing`): v10.0.16 enables the session (`ep_enable_3`) and
then answers. v11.0.1, and main on 2026-12-25, make the session (`ep_init_session_3`), answer, and only then put it in force (`ep_start_session`).
There the events are enabled first and the provider's own setting last (`EtwCallbackCommon`). Most GC events ask only
whether they are enabled; GCStart asks the provider's setting too (`ETW::GCLog::FireGcStart`). So in between a collection comes
without its start, and just before that with nothing at all. The runtime counts none of it as lost: it was never written.

One thread serves all requests, and it puts the session in force before it takes the next. So the answer to any second request comes after.

## What it means for DrHook

- `GcMonitor.TryOpen` returned a session that was not yet in force, and a reply could count a collection too few without saying so. It now makes
  a second request, and is open when that is answered.
- The tests that collect right after an open do the same.
- It fits macOS x64's `NettraceReaderTests` with no start of 5 (run 51724081541) and the sessions in finding 156 that had some or none. The
  same machine type lacks starts in one session of five here.
- `drhook_snapshot` samples for a second or more, and does not count; it is left as it is.
