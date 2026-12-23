# ADR-018: Debugging a Multi-Threaded Target — What a Stop Shows of Each Thread, Choosing One, and What a Step Does to the Others

**Status:** Accepted — 2026-12-23

What a stop shows of its threads, and choosing one (questions 1, 2, 5 and 6), are decided below; Martin approved the design on 2026-12-23. What a step does to the
other threads, the hits that wait behind a stop, and async (questions 3, 4 and 7) are still questions.

## The question

Martin, 2026-12-15, after a Pause stop turned out to show nothing: "If a pause stops everything, we don't actually know
one single location, but one location for each thread, only possibly at the same location. Then we could select which
thread to view, including its stack etc. And switch thread. A step would be for the single, viewed thread. What would
happen in other threads? Would they step as well? This is most likely an ADR for advanced thread debugging, requiring
some analysis before we proceed. The snapshot provides some of this already."

And earlier the same day: "Single threading is deterministic, multithreading is *not* deterministic. I solve
multitasking by not doing it. If I have to do it, I'm very, very, careful."

DrHook cannot choose its targets' threading. A .NET program runs work on the thread pool, in async continuations and on
threads of its own. A debugger of such programs meets their threads whether or not it shows them.

## Context

### What DrHook does today (verified 2026-12-15)

- **Every stop halts every thread.** ICorDebug has no stopping one thread: at a breakpoint, a step, an exception or a
  pause, the process is synchronized and all its managed threads are halted.
- **A stop names at most one thread.** A breakpoint's, a step's or an exception's stop names the thread of its
  callback (`CallbackPump`, `_stopThread = e.Thread`). `drhook_locals`, `drhook_expand`, the conditions and logpoints,
  and the steps act on that thread. No reply says which thread it is: `currentState` holds the top frame and the
  stack, and no thread id or name.
- **A Pause stop names none,** nor does the launch's entry-module hold: no thread stopped the process. A Pause stop
  shows "(no frame)" and an empty stack, and `drhook_locals` returns no variables. A step there ended the session's
  callback pump with a `NullReferenceException` until `8ec62f7`, which refuses it and makes the reply say what a Pause
  stop gives.
- **A step continues the whole process.** `Stepping.Arm` creates a stepper on the stop's thread, and the pump then calls
  `ICorDebugController.Continue`: every thread runs while the step does. DrHook never calls
  `ICorDebugThread::SetDebugState`, so it freezes no thread. Its controller interface declares `EnumerateThreads` and
  `HasQueuedCallbacks` (`Interop/CorDebug.cs`), and nothing calls either.
- **A step runs to the next line of the user's code** since 2026-12-15 (finding 127): `StepRange` over the current
  statement and the method's hidden code, as a Just My Code step that stops only in modules with a PDB. Before, every
  step over or into was one IL instruction. The step runs on the stop's thread, with the whole process continued.
- **Other threads' hits come one stop at a time.** When several threads reach a set breakpoint before the process is
  halted, ICorDebug delivers each hit at a later `Continue`. With the breakpoint still set, consecutive stops can be on
  different threads, and nothing in a reply tells them apart. With it removed, DrHook resumes them
  ([finding 126](../../../poc/drhook-engine/findings/126-removed-breakpoint.md)).
- **A Pause of busy threads is not prompt.** On the 4-core test runners, pausing a target with 8 threads looping
  through one line took 1 to 7 s, and once on Windows arm64 had not ended after 70 s (probe 126, finding 126). On
  omega and omega-windows it took well under a second.
- **`drhook_snapshot` already sees every thread**, without stopping the target: each sampled thread's state and
  innermost named frame, and the distinct managed stacks with the threads in each (EventPipe). It sees only threads
  that ran managed code during its capture, and it reads no variables.

### What other debuggers do (not verified here)

Visual Studio and Rider show a Threads view at a stop: each thread with its id, name and location, one of them
current; switching the current thread switches the stack and the variables shown. Both can freeze a thread, so that it
stays halted when the process continues, and Rider documents parallel stacks for threads and async work
(ADR-010's references). How each steps one thread while the others run is to be observed, not assumed: Rider on
macOS is DrHook's reference for ICorDebug behaviour.

## Questions

1. **What a stop shows of the threads.** Every thread with its id, name and top frame, at every stop or on request?
   Which threads: managed only, or every thread ICorDebug enumerates? Does each reply name the stop's own thread?
2. **Choosing a thread.** Which tools act on the chosen thread: locals, expand, frames, evaluation, steps? Does the
   choice last across stops, or does each stop choose its own? What is chosen at a Pause stop, which names none?
3. **What a step does to the other threads.** They run today. Frozen, they cannot change what the stepped thread
   reads, but a frozen thread holding a lock the stepped thread needs makes the step never complete. Is it the
   operator's choice, per step? What does the reply say when another thread's stop comes before the step's?
4. **Hits waiting behind a stop.** Should a stop say that other threads' callbacks are queued
   (`ICorDebugController::HasQueuedCallbacks`), so the operator knows the next stop may be another thread's?
5. **`drhook_snapshot` and a thread view at a stop.** One view of the threads, or two? The snapshot needs no stop and
   reads no variables; a stop's view reads variables and needs the target halted.
6. **A Pause that takes long.** If thread debugging starts from a Pause, does it hold where a Pause takes seconds?
7. **Async.** A logical stack across continuations on several threads. Out of scope here unless the analysis says
   otherwise.

## Decisions (2026-12-23)

They were called for by a hang: a deadlock could not be diagnosed from its start to its end
([finding 148](../../../poc/drhook-engine/findings/148-who-holds-the-lock.md)). The snapshot showed where two threads waited, an attach needed a breakpoint that a hung
program never reaches, and a pause named no thread. Probe 148 did the first of the analysis below: at a pause, every thread and its stack can be read.

1. **`drhook_threads` shows every thread, on request, at any stop** (question 1). Each with the operating system's id, its managed id, its name, and its stack with lines, as far as it is
   given. The stop's own thread, if there is one, is marked. Threads with no managed frame are counted and not listed. No other reply grows: a stop still tells its own thread only.
2. **It tells what a thread waits for, and who holds it,** for a monitor and for a `System.Threading.Lock`:
   - On .NET 10 the debugger answers for a monitor. On .NET 11 it answers with nothing and no error, which is never told as "waits for nothing": the holder is then read from the lock the
     waiting frame has in hand.
   - The awaited object is named by the variable that holds it, when one does. Where several could be meant, all are given, and the reply says that it is not certain.
   - A holder that cannot be read is told as not known.
   - Threads that wait for each other in a circle are told as a deadlock.
3. **A thread and a frame are chosen in each call** (question 2). `drhook_locals` and `drhook_expand` take `thread` and `frame`; without them they read the stop's thread and its newest frame, as
   today. Nothing stays chosen between two calls, so no reply depends on an earlier one. At a Pause stop there is no thread to fall back on, and `thread` is required.
   This is ADR-010's frame selection too, without a tool of its own: `drhook_threads` gives the frames.
4. **`drhook_attach` without a breakpoint halts the program at once.** `sourceFile` and `line` are given together or not at all.
5. **Two views, not one** (question 5). `drhook_snapshot` is for a program that runs, `drhook_threads` for one that is halted
   ([finding 143](../../../poc/drhook-engine/findings/143-snapshot-of-a-held-runtime.md)'s rule).
6. **A Pause that takes long** (question 6) changes nothing here: the threads are read once it has come.

Steps, conditions and evaluations stay on the stop's own thread.

## Analysis before any decision

1. Read the ICorDebug contract for `ICorDebugProcess::EnumerateThreads`, `ICorDebugThread::GetID` and
   `SetDebugState`, `HasQueuedCallbacks`, and a stepper's behaviour when another thread's callback is queued.
2. Observe Rider on the same targets: its thread view at a pause and at a breakpoint, a step with other threads
   running, and a frozen thread.
3. Probes, each one question:
   - at a Pause stop, enumerate the threads and walk each one's stack;
   - a step on one thread while another thread hits a breakpoint: which stop comes, and what the step does next;
   - a step with the other threads frozen, and one whose stepped thread waits on a lock a frozen thread holds.

## Related, decided separately

- **Source-line stepping.** Built 2026-12-15 on Martin's word ("Linestepping should work"), apart from this ADR:
  finding 127. What a line step does while other threads run is question 3's.
- **Frame selection** is ADR-010's Tier 2 (`drhook_frames`, `drhook_locals` with a frame). A thread choice and a frame
  choice would be read together.
