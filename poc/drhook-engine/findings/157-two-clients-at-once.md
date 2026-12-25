# Finding 157 — on Windows, two diagnostics requests at once can silence a .NET process for good

Probe: `157-two-clients-at-once.cs`, with neither DrHook nor a debugger nor the diagnostics library. It came from probe 156, where a
runtime on omega-windows answered nothing for 60 s while its server thread waited for a client.

## What is shown

omega-windows (Windows 26300 arm64, 4 cores). Two threads ask a sleeping .NET process for its info, over and over.

| Target | In turn, 15 s | At once |
|---|---|---|
| .NET 10.0.16 | 267,278 and 205,288 answers | silent after 384 and after 7 |
| .NET 11.0.1 | 267,852 and 205,078 answers | silent after 1,346 and after 15 |

Each time it fell silent, one client was connected and unanswered, and the other could not connect; nor could a third. In the second
pair of runs both clients then left, and a new one could still not connect in 10 s. The target itself ran on, and ended normally.

## Why

The runtime's server (`ds-ipc-pal-namedpipe.c`, `ds_ipc_listen`) creates a pipe instance, then calls `ConnectNamedPipe` on it. When a
client connects between the two, the call returns `ERROR_PIPE_CONNECTED` and Windows does not signal the event. The runtime goes
on as if it were signalled, and `ds_ipc_poll` waits on it for ever. The instance is taken, so no other client gets in. A client that
waits for a free instance is let in as soon as one is created, so two requests that overlap meet the gap easily. The native stacks
of the stuck process (lldb, Microsoft's symbols) had the server thread in `ds_ipc_poll`. The code is the same in v10.0.16, v11.0.1 and
main on 2026-12-25. macOS and Linux listen on a socket and do not have it.

That the event is the reason is read from the source; the pattern it predicts is what was measured.

## What it means for DrHook

- `drhook_snapshot` asks from drhook-mcp, and the monitor's opening and closing from the worker. If two overlap on one target, or one
  overlaps with another tool's (dotnet-counters, Visual Studio), a Windows target can stop answering for the rest of its life. The
  debugger does not use this channel and goes on. Not guarded against yet.
- `Capture_CountsTheGarbageCollections…` on Windows x64 in CI had no answer in 10 s, with other tests asking the same process. This fits,
  and is not proven. The unit tests that ask their own process now take turns.
