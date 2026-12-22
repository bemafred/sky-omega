# Finding 139 — once, the runtime never finished suspending a thread in a tight loop, and the whole process stood still

**Status:** OPEN, seen once — 2026-12-22, on omega (macOS 27.0.1 arm64, .NET 10.0.16). Not reproduced.

## What was seen

`DrHook.Engine.Tests`, which takes 18 s, had run for 9 minutes with one core busy. It was the suite's first run from a
build with SDK 11.0.101 for net10.0, under `dotnet test`. One of its tests samples its own process with `drhook_snapshot`'s
`StackInspector` while a thread runs a tight loop on purpose
(`while (!Volatile.Read(ref stop.Value)) turns++;`, `StackInspectorTests`).

- The sample profiler's thread was in `ThreadSuspend::SuspendAllThreads`, waiting and asking again
  (`minipal_microdelay`). It pauses every managed thread for each sample.
- The looping thread ran its managed code all the time, in cooperative mode. It was not stopped in at least 9 minutes.
- Every other managed thread that wanted to go on waited in `Thread::RareDisablePreemptiveGC`. The diagnostics server's
  thread was one of them, so the process answered no diagnostics request. A `drhook_snapshot` of it waited until the
  process was killed.

The stacks are in [`139-suspension-never-completes/omega-threads.txt`](139-suspension-never-completes/omega-threads.txt).

## What it means

- The loop is legal code, and the runtime is to be able to stop it. The failure is in the runtime's suspension.
- Whoever asks for a suspension could meet it: the sample profiler, a garbage collection, or a debugger. So a user's
  program with such a loop could be stopped for good by `drhook_snapshot`, as by any other sampler. That is a reading of
  the stacks. It has been seen only in this test.

## How often

| Runs afterwards on omega, runtime 10.0.16 | Built with SDK 11.0.101 | Built with SDK 10.0.405 |
|---|---|---|
| the test alone, a process each | 0 of 150 hung | 0 of 150 hung |
| the whole suite, two at a time | 0 of 25 hung | 0 of 25 hung |

These runs started the test program directly, not through `dotnet test`.

## Not known

- Why the loop was not stopped. The runtime interrupts such a thread with a signal; whether the signal was lost, or came
  each time at a place where the thread cannot be stopped, was not looked at.
- Whether the compiler of SDK 11 has a part in it. One hang cannot tell.
- `drhook_snapshot` has no limit on its wait for the runtime's answer. It is to get one, and to say that the runtime did
  not answer.
