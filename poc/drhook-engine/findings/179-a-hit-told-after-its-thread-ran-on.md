# Finding 179 — a breakpoint's hit can be told after its thread has run on from the breakpoint

**Status:** seen and measured 2026-12-30 and 2026-12-31 on macOS, Linux and Windows arm64, with the program on .NET 10.0.16 and on .NET 11.0.1.
Cause found 2026-12-31, in .NET's runtime: when it stops the program for the debugger it can pass a thread over, and that thread runs on
while the debugger is told that all threads are at rest. The lines are the same in `main`, `release/10.0` and `release/11.0` as fetched that
day. DrHook cannot prevent it. It says where the thread stands, and does at such a hit everything that does not read the thread's frame.
Reported to Microsoft on 2026-12-31 as [dotnet/runtime issue 140103](https://github.com/dotnet/runtime/issues/140103).

## What was seen

A debugger takes this for granted: when a breakpoint's hit is told, the program stands still and the thread that hit it stands at the
breakpoint. A condition is read in that thread's newest frame, and so is a logpoint's message.

Twice a stop of DrHook's did not fit that, and neither time said why. On 2026-12-29, on Windows arm64 with .NET 10.0.16, a condition was read on
a thread whose newest frame was none of the program's, and the stop was told as the condition's fault. Since 2026-12-30 the session asks at every
hit where its thread stands (`HitThread`, the anomaly `HitAwayFromItsBreakpoint`), and that check spoke on omega the same evening.

Probe 180 makes it happen on `develop` as it is, with no step and no evaluation: many threads pass one line with a breakpoint, lap after lap, in
several debug sessions at once. Each session has 1,200 passes of the line.

| Machine | Way of the probe | Sessions | Sessions with such a hit |
|---|---|---|---|
| omega, macOS arm64 | `runs`: 30 async calls on the pool's threads, a condition that is never true | 856 | 6 |
| omega | `steps` and `among`: the same, while the probe steps | 144 | 0 |
| omega | `burst`: 12 threads let go together by a barrier, the same condition | 160 | 0 |
| omega | `told`: the 30 async calls, no condition, every hit a stop | 600 | 4 |
| omega | `notify`: the 12 threads, no condition, every hit a stop | 2,400 | 10 |
| omega-ubuntu, Linux arm64 | `told` | 400 | 0 |
| omega-ubuntu | `notify` | 400 | 3 |
| omega-windows, Windows arm64 | `told` | 400 | 0 |
| omega-windows | `notify` | 400 | 1 |

Half of each row's sessions ran the program on .NET 10.0.16 and half on .NET 11.0.1, and both runtimes showed it on each machine. omega ran six
sessions at once, the virtual machines two. No x64 machine was tried.

## What is established

1. **The hit is real.** In every session with such a hit that ran to the program's end, the session counted 1,200 hits and the program counted
   1,200 passes of the line. No hit is made up and none is lost.
2. **It is the hit of the thread it is told for.** In the way `notify` each of the 12 threads passes the line 100 times. In all 14 sessions with
   such a hit on the three machines, every thread was named by exactly 100 hits. A hit given to the wrong thread would show as one thread at 101
   and another at 99.
3. **The thread stands elsewhere when the hit is told, and further on.** Its newest frame is in a wait: the barrier's wait of the next lap
   (`ManualResetEventSlim.Wait`, `Monitor.Wait`, `WaitHandle.WaitForMultipleObjectsIgnoringSyncContext` on Windows), or the pool's wait for work
   in the way with async calls. Once it stood in a call the breakpoint's own method had made after the line. So the thread ran on after it had
   reported its hit.
4. **It is no old view of the debugger's.** After the debugger library was told to drop everything it keeps about the program's state
   (`ICorDebugProcess4::ProcessStateChanged(PROCESS_RUNNING)`, which is not in the public `cordebug.idl` and was used in a scratch copy only), the
   thread was read at the same place again, in five of five cases.
5. **Several such hits can come in a row for one thread**, up to six, with the program at rest between them as far as the other threads show.
6. **DrHook's own continues are counted right by the debugger library.** With every answer of `ICorDebugController::Continue` recorded, no
   continue in a session with such a hit was answered as one too many (`CORDBG_E_SUPERFLOUS_CONTINUE`).

## Why

Read from the runtime's own log, and from its source.

**The log.** .NET's runtime keeps a log in memory, the stress log, when it is asked to (`DOTNET_StressLog=1`). Probe 181 runs probe 180's
program of 12 threads with that log on, and at the first hit whose thread has left it has the runtime write a dump, from which Microsoft's
`dotnet-dump` reads the log.

| Machine | The program on | Sessions | Sessions with such a hit, each with its log |
|---|---|---|---|
| omega, macOS arm64 | .NET 10.0.16 | 1,500 | 11 |
| omega-ubuntu, Linux arm64 | .NET 10.0.16 | 300 | 3 |
| omega-ubuntu | .NET 11.0.1 | 300 | 2 |

The 16 logs say the same. This is one of them, from omega, oldest line first; `>>` marks the thread whose hit was told late, and a line "entering ... and leaving: n times" stands for
n pairs of lines:

```
   9ce31f8  D::RART: Releasing all Runtime threads for AppD 0x0.              the continue before
   9ce31f8  D::HIPCE: finished handling event
   9ce3233  D::SendIPCEvent DB_IPCE_BREAKPOINT to outofproc appD ...          another thread sends its hit
   9ce3233  D::SAT: sync all threads.
   9ce3233  D::TART: Trapping all Runtime threads.                            and begins the stop: every thread is to be marked
>> 9ce322e  RareDisablePreemptiveGC: entering. Thread state = 21020, and leaving: 5 times
   9ce31f8  DRCT::ML:: threads still syncing after sweep.
   9ce322b  D::SendIPCEvent DB_IPCE_BREAKPOINT to outofproc appD ...
   9ce322b  D::SAT: sync all threads.
>> 9ce322e  D::SendIPCEvent DB_IPCE_BREAKPOINT to outofproc appD ...          the thread sends its own hit
>> 9ce322e  D::SAT: sync all threads.
>> 9ce322e  RareDisablePreemptiveGC: entering. Thread state = 21020, and leaving: 17 times
   9ce31f8  DRCT::ML:: wait set empty after sweep.
   9ce31f8  D::SC: suspension complete
   9ce31f8  D::SSCIPCE: sync complete.
   9ce31f8  D::SendIPCEvent DB_IPCE_SYNC_COMPLETE to outofproc appD ...       the debugger is told that all threads are at rest
```

1. **The program was not continued between the thread's sending of its hit and the telling of it.** No release of all threads (`D::RART`)
   lies after the sending, in any of the 16 logs. So the debugger's side, .NET's debugger library and DrHook, did what it should: it continued
   nothing with a hit outstanding.
2. **The runtime did not mark the thread.** `RareDisablePreemptiveGC` is where a thread that comes back to managed code is held while a stop
   is under way, and it logs the thread's state when it is entered. A thread that is to be held has the bit `0x8` in it,
   `TS_DebugSuspendPending`: such a thread shows `21028` or `121028` there and does not leave until the continue. While the threads are being
   marked, one by one, a thread can still come back unmarked, and several do in these logs. The marking is done under the thread store lock,
   which a thread needs to send a hit; so once any other thread has sent a hit, the marking has ended. From there on, in each of the 16 logs,
   exactly one thread comes back without the mark: the thread whose hit is told late. It does so 5 to 35 times after its own sending, 17 times
   in 12 of the logs, which is one lap's waits; its state is `21020` in the log above, and it leaves at once each time. Every other thread
   that comes back after the marking has the mark and is held.
3. **So it ran on**: through the breakpoint, where it sent its hit like any thread, and on to its next wait. In 9 of the 16 logs it still came
   back to managed code after the runtime had sent `DB_IPCE_SYNC_COMPLETE`.

**The source.** `Thread::SysStartSuspendForDebug` in `src/coreclr/vm/threadsuspend.cpp` marks the threads when a stop begins. Where the
runtime does not suspend a thread before it looks at it (`!UseContextBasedThreadRedirection()`: on Linux and macOS, and on Windows where it
uses the special user-mode APC, as on Windows arm64), the thread keeps running while it is looked at, and the loop reads its mode twice:

```cpp
if (thread->m_fPreemptiveGCDisabled && str == STR_Success)     // in managed code: mark it, and wait for it to come to a safe place
{
    ...
    thread->MarkForSuspension(TS_DebugSuspendPending | TS_DebugWillSync);
    ...
}
else if (!thread->m_fPreemptiveGCDisabled)                     // outside managed code: mark it, so that it is held when it comes back
{
    thread->MarkForSuspension(TS_DebugSuspendPending);
    ...
}
```

A thread that is outside managed code at the first read and inside at the second takes neither branch. It gets no mark at all: nothing holds
it when it next comes back to managed code, and the sweep that decides when all threads are at rest does not wait for it. The comments in the
function treat the race between a read and the marking that follows it, in both branches. They do not treat the one between the two reads.
The lines are the same in `main` (commit `7cda9a308b1c`), `release/10.0` and `release/11.0`, fetched 2026-12-31.

It fits what probe 180 saw. A thread comes back from a wait, which is a change from outside to inside managed code, at the moment another
thread hits the breakpoint and begins the stop: the 12 threads of the way `notify` are let go together by a barrier for exactly that. The hit
is real and the thread's own. The thread stands further on. One thread can send several hits in one stop, since nothing holds it. And all
three machines are arm64 machines that take this path.

**What it means beyond a breakpoint's hit.** During such a stop one thread of the program runs managed code while the debugger reads the
program: what is read of that thread is read while it moves, and the thread can change what the others' frames show. It is noticed here only
because the thread sent a hit. A thread passed over that hits no breakpoint is not noticed by anything.

## What is not shown

- **The two reads as the cause, by experiment.** That the thread is not marked is measured. That the two reads are where it is passed over is
  read from the source: no other way was found in that function to leave a live thread unmarked (the other one is a thread the debugger itself
  has suspended, which DrHook never does). No runtime was built with the reads changed.
- **Windows' log, and .NET 11's on macOS.** The log was read on macOS arm64 with .NET 10.0.16 and on Linux arm64 with both runtimes.
  `dotnet-dump` 11.0.756701 does not read a dump of a program on .NET 11.0.1 on macOS ("Mach-O thread state exceeds its load command"), and
  probe 181 was not run on Windows. The signature of probe 180 is the same there.
- **x64.** No x64 machine was tried. Linux and macOS x64 take the same path in the source. Windows x64 suspends a thread before it looks at it
  unless it uses the special user-mode APC, so the two reads agree there.
- **How often outside this probe.** The probe is built to bring threads back from a wait at the moment a stop begins. A program with one
  thread at a breakpoint and the others idle gives the race far less room.
- **Whether Visual Studio or Rider meet it.** They use the same runtime.

## What DrHook does about it

The frame the hit came in is gone when the hit is told, so nothing that reads it can be asked. Since 2026-12-31 DrHook leaves out exactly that,
and does the rest as at any hit (`HitThread.WithoutItsFrame`):

- **The hit is counted**, as every hit.
- **A breakpoint without a condition stops**, and the stop says where the thread stands: "Thread N, whose hit this is, does not stand at the
  breakpoint: it is in X, and none of its frames runs M, the breakpoint's method."
- **A condition cannot be judged**, so the hit stops and says that the condition was not evaluated. This is a stop the condition did not ask
  for. It is told, not hidden: whether the condition held is not known.
- **A hit count without a condition is judged as ever**: without a condition every hit is a match.
- **A logpoint logs and runs on.** Its message cannot be rendered, so the log has a record marked as a fault that says where the thread stands
  and that the message was not rendered. A logpoint so keeps one record for each hit. Until 2026-12-31 it stopped.
- **The anomaly `HitAwayFromItsBreakpoint` is raised** each time, with the thread's frames.

Measured with the probe's way `logs`, a logpoint at the line of the 12 threads whose message reads a parameter: 1,200 sessions on omega, half
on each runtime. Every session ran to the program's end with no stop, and had 1,200 log records for 1,200 passes. Seven sessions had one
record that was not rendered. In each of the seven, one thread had 99 rendered messages and the other eleven had 100: the message that is
missing is that thread's own, which is the same as point 2 above, read from the program's own value.

A step's end is judged the same way since 2026-12-30: when the stepped thread's hit of one of the step's own breakpoints is told with the thread
elsewhere, the stop says so.

## The probes

`180-is-a-hit-told-for-a-thread-that-has-left.cs`, with `180-crowd-target.cs`: whether it happens, how often, and whose hit it is. Its ways are
named in its head. `181-what-the-runtime-logged-at-a-hit-told-late.cs`, with the same program: what the runtime logged. It needs Microsoft's
`dotnet-dump`, and a Full dump of this program is 7 GB on macOS; the probe deletes it once the log is read. The answers of the runs above are on
omega, `~/diag/p180/` and `~/diag/p181/`, with the logs in `~/diag/p181/logs/` there and on omega-ubuntu.
