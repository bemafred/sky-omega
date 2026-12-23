# Finding 148 — a deadlock from start to finish: DrHook shows where the threads wait and not for what; the debugger can still find out, on .NET 11 only the long way round

**Status:** measured 2026-12-23 on omega (macOS 27.0.1 arm64), omega-ubuntu (Ubuntu 26.04.1 arm64) and omega-windows (Windows 11 arm64), on .NET 10.0.16 and 11.0.1, one run of each, the same
answers on all three. Built the same day as [ADR-018](../../../docs/adrs/drhook/ADR-018-debugging-a-multi-threaded-target.md)'s `drhook_threads`.

## Why

ADR-016's production gate "Scenarios" asks for each scenario from its start to its end. "Diagnosing a hang" had not been tried. On 2026-12-23 it was, with the live drhook-mcp on omega and a program in
which two threads each hold one lock and wait for the other's.

| Step | What came of it |
|---|---|
| `drhook_snapshot` | both threads in `Monitor.Enter` under `Bank.Transfer`, main in `Thread.Join`: where each waits. No thread names, no lines, no lock, no owner, and no anomaly |
| `drhook_attach` | needs a breakpoint, which a hung program never reaches: it waited its two minutes, and the MCP client moved the call to the background after 120 s |
| `drhook_pause` | halted the program, and named no thread, no stack and no lock; `drhook_locals` refused |
| `drhook_detach` | clean; the program lived on |

## What the debugger can find out

[Probe 148](../148-who-holds-the-lock.cs) pauses the flawed target in its `transfers` mode and asks in two ways, for accounts locked as objects (a monitor) and with `System.Threading.Lock`.

| | .NET 10.0.16 | .NET 11.0.1 |
|---|---|---|
| Monitor: what does this thread wait for? (`ICorDebugThread4::GetBlockingObjects`) | the object | **nothing, with S_OK** |
| Monitor: who holds this object? (`ICorDebugHeapValue3::GetThreadOwningMonitorLock`) | the thread, and how many times | the thread, and how many times |
| Monitor: the awaited object among the thread's own arguments and locals | there, held by the other thread | there, held by the other thread |
| `Lock`: either question | nothing | nothing |
| `Lock`: the lock itself, as `this` of the waiting frame `System.Threading.Lock.TryEnterSlow` | can be read | can be read |

- **The empty answer on .NET 11 must not be told as "waits for nothing".** The implementation is gone from the runtime's data access layer at v11.0.1, and the call still succeeds.
- **On .NET 11 a monitor waits in `Lock.TryEnterSlow` too,** so one way serves both kinds there.
- **What a thread has in hand can hold more than one object that another thread has locked.** Then the awaited one is among them, and which it is is not certain by this alone.

## What was built on it

`drhook_attach` without a breakpoint, then `drhook_threads`: the same deadlock is told in half a second on omega, with the threads' names, the line, the variable that holds the awaited lock, and
who holds it. `HangTest` covers both kinds of lock, and passes on x64 as well (zbook, .NET 10.0.16 and 11.0.1).

- **The holder of a `Lock` is in its field `_owningThreadId`.** On .NET 10 that is the operating system's id, unsigned, 64 bits wide on macOS; on .NET 11 the managed id, signed. The
  field's type tells which.
- **On .NET 11 a monitor's holder is read the same way,** from the `Lock` that the runtime keeps for it. Which object it belongs to is not told, so the variable is the one whose object the holder
  has locked: `certain: false`.
- **The C# compiler gives a `lock` on a `System.Threading.Lock` no line of its own.** Its code belongs to the statement before it in the PDB, and the stack shows that line. A `lock` on an
  object has one.

## Not known

- Semaphores, events and tasks have no owner that the runtime keeps. Such a thread is shown without `waitsFor`, and its stack says where it waits.
