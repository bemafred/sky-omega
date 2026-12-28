# ADR-024: A Step Made of Breakpoints — on Windows arm64 DrHook Steps Without .NET's Step

**Status:** Accepted — 2026-12-28. Martin asked for it the same day ("Let's make it work"), after
[finding 177](../../../poc/drhook-engine/findings/177-a-step-among-threads-ends-the-program.md), and approved it that evening. Nothing of it is
built. The first four of what was to be shown before it is built are shown (probes 174 to 176, the same evening), and decisions 2, 3,
4 and 6 are worded by what they showed; the fifth needs the step as built.
The numbers 022 and 023 are held by two drafts that are not in the repository yet (a step at an `await`, and an evaluation that runs alone).

## The question

On Windows arm64 a step in a method that other threads run can end the program with `Internal CLR error (0x80131506)`. The fault is in
.NET's runtime. What should DrHook do, so that its steps do not meet it?

## Context

[Finding 177](../../../poc/drhook-engine/findings/177-a-step-among-threads-ends-the-program.md) has the cause and the measurements. In short:

- .NET's step puts traps of its own into the stepped method. A thread that hits a trap which is not for it is let pass by the runtime **without a
  stop**: it runs the one instruction under the trap from a side buffer, with the processor's single-step flag.
- When .NET's own APC for suspending threads reaches that thread just then, the single step fires inside Windows, .NET takes that address for its
  buffer's, and the program dies.
- A thread that hits a **breakpoint** is not let pass like that. It reports the hit and waits, the program stops, DrHook judges the hit and lets the
  program run on. Only then does the thread pass the breakpoint.

Probe 173, omega-windows, 30 threads in one method and one of them taken through it, half of the runs on .NET 10.0.16 and half on 11.0.1:

| Way | Wrong runs | A right run took, median |
|---|---|---|
| a step over as DrHook makes it today: .NET's step with guards beside it (ADR-021) | 3 of 32 | not measured |
| a step over with .NET's step alone | 33 of 342 | 1.3 s |
| breakpoints alone, true of the one thread, the program let run from each to the next | 0 of 250 | 2.2 s |
| a step out as DrHook makes it today, while the other threads come back to the same place | 5 of 100 | 1.7 s |
| a step into a method of the program's own, as DrHook makes it today | 0 of 200 | 2.0 s |

.NET's step alone failed 25 times in the very runs in which breakpoints alone did not fail.

So ADR-021's guards do not help here, and they cannot: the traps that do the harm are .NET's.

Two facts from before:

- **A step over made of breakpoints alone ends where .NET's does, almost always.** Probe 155 ran seven walks with guards alone, through branches,
  loops, a switch, a return, a recursion, an iterator, an exception and a method another thread runs, on omega and on omega-windows: every walk
  reached its end; 431 and 432 stops were where a plain step ends, and 22 on each were at the next statement after a return, where a plain step
  stops inside the calling statement (ADR-021, "What was shown before it was built").
- **Passing a breakpoint uses the single-step flag too.** On machines that lose the flag by themselves (GitHub's Windows arm64 runners, finding 154)
  a thread gets stuck in about 1 of 250,000 passes ([finding 169](../../../poc/drhook-engine/findings/169-a-thread-stuck-passing-a-breakpoint.md)).
  .NET's own traps cost the same pass.

No setting of .NET turns the APC off.

## Decision

1. **On Windows arm64 a step is made of DrHook's breakpoints, and .NET's step is not used.** DrHook sets breakpoints where the stepped thread can
   stop next, lets the program run, and judges every hit. The stepped thread's hit, in the frame the step began in or in a caller, is the step's end. It
   is an ordinary step: the reply says nothing of guards.
2. **A step over** sets breakpoints at every statement of the method but the one the thread stands at, and at the place the method returns to.
   The statement stood at gets none, because .NET's step has none there either: a step over a one-line lambda that a library calls in a loop ends
   after the loop, in both (probe 175).
3. **A step out** sets a breakpoint at the place the method returns to.
   That place is the address at which the nearest caller with source stands, in its compiled code, and a hit there ends the step only in that
   caller's frame: in a recursion the same address is where the stepped method's own callee comes back to. When library code called the method
   (a lambda in a query, a thread's or a task's body), .NET's step out ends in the library's code, which has no source; this one ends back in the
   caller with source, or, when there is none, lets the program run.
4. **A step into** is a step over that also stops in a method the thread goes into: breakpoints at the first statement of every method that has
   source, and at every statement of an iterator's or an `async` method's body, which is entered again where it left off (the PDB names those
   methods). The stepped thread's hit there, in a deeper frame, is the step's end. This is the costly one, see "What it costs", and it is built last.
5. **Every other hit is run on from, without a limit.** Another thread's hit, and the stepped thread's in a deeper frame of the same method (a
   recursion), stop the program, are judged, and the program runs on. ADR-021's limit of 10 goes: there is no step of .NET's to fall back on.
6. **An exception that leaves the frame.** When the runtime tells that it has found the handler for an exception on the stepped thread, DrHook adds
   breakpoints at the statements of every caller with source of the method the step began in. If the handler is in one of them, the step ends at
   its first statement, or before it in a `finally` that runs on the way, as a plain step does. The breakpoints set before stay, and so does the rule
   of decision 1: a handler in a method the statement called is none of the step's. A step that begins while an exception is on the thread, in a
   `finally` or a `catch`, has those breakpoints from its start: the runtime tells of the handler once only.
7. **A step that has nowhere to stop** (the method ends, and no caller has source) lets the program run, as .NET's does.
8. **Beside the user's breakpoints** the rules are ADR-021's (decision 5): the stops queued at one place are one stop, and the user's breakpoint
   names it; the step's breakpoints are taken away before a condition or a log message is evaluated, and set again if the user's breakpoint declines;
   a detach, a pause and the session's end take them away first. They are in no list and no reply.
9. **Only on Windows arm64**, on every such machine, as a class of its own chosen when the session starts. Elsewhere .NET's step stays: it has not failed
   there, and a step made of breakpoints stops the whole program at every hit of another thread.
10. **Tested on every platform.** The tests can choose this step on any platform, as they choose the guards today.
11. **ADR-021 is superseded by this one when the step into is built.** Until then its guards stay, beside .NET's step, for a step into alone.

## What it costs

- **Every hit of another thread is a stop of the whole program.** In probe 173 a run of 30 threads took 2.2 s this way, where .NET's own
  step took 1.3 s. A program whose other threads are busy in the stepped method runs slowly while a step is under way. It still runs right.
- **A step into sets a breakpoint in every method with source.** In a program of 5,000 methods that is 0.4 s for each step into on omega-windows
  (0.19 s to set them and 0.21 s to take them away, about 0.08 ms a method), 0.35 s on omega-ubuntu and 0.16 s on omega, where .NET's step takes
  3 to 20 ms (probe 176). And while such a step is under way, a thread that goes into any method of the program's is a stop: 30 to 55 ms each on
  omega-windows. A step over 20 ms of the library's work took 1.2 to 2.1 s there with four threads that call methods as fast as they can, and
  0.4 to 1.0 s with four that call one each millisecond. It ended every time.
- **A step over costs what DrHook's step costs there today**, which sets guards: 38 to 44 ms in a method of 300 statements against 42 to 49 ms,
  and 9 ms against 10 ms in one of 60 (probe 175).
- **On machines that lose the flag, more passes.** Each hit that is run on from is one pass, 1 in 250,000 of which leaves a thread stuck there
  (finding 169). ADR-021 bounded that at 10 passes for each step. This ADR does not, because .NET's traps were not bounded either and did not stop
  the program for a judgement.

## What it does not cover

- **A thread that passes one of the user's own breakpoints that stays set** uses the same side buffer. No such run failed (0 of 32 with eight
  breakpoints that every thread hits and none stops at), and the reading of finding 177 says why, but it is not shown that it cannot.
- **A garbage collection** suspends threads with the same APC. Not seen, not excluded.
- **A method with no source**, where a step is one instruction of .NET's step, as today.
- **The fault itself** stays in .NET. It is reported to Microsoft as
  [dotnet/runtime issue 139968](https://github.com/dotnet/runtime/issues/139968) (2026-12-28).

## Other ways considered

- **Hold the other threads still during a step**, and step with .NET's step as before. No other thread then meets a trap. But a step over a line
  that waits for another thread (a lock, a task's result, a `Join`) never ends until the threads are let go, and the only sign of that is time. It
  also changes what the program does under a step, which is [ADR-018](ADR-018-debugging-a-multi-threaded-target.md)'s open question 3, and the user's
  choice there.
- **Keep .NET's step for a step into**, since only .NET knows where a call goes. A step into a method of the program's own did not fail in 200 runs:
  .NET's traps are there for microseconds. But a step into a line that calls nothing of the program's own is a step over made of .NET's traps, and as
  exposed as a step over is today. DrHook cannot tell the two apart beforehand. This is how a step into stays until decision 4 is built.
- **Find the called method from the statement's code**, and set a breakpoint only there. It works for a plain call. For a virtual call, an interface, a
  delegate or code of the program's that a library calls back, the statement does not say where it goes.
- **Leave it, and wait for .NET.** A debugger that can end the program it looks at is not one to rely on, and when a fix would come is not known.

## What was shown before it is built

Probes 174 to 176, on omega (macOS arm64), omega-ubuntu (Linux arm64) and omega-windows (Windows arm64), each on .NET 10.0.16 and on 11.0.1. The
results were the same on all six.

1. **.NET takes a breakpoint at the place a method returns to** (probe 174). The caller's frame gives the offset it stands at in its compiled code
   (`ICorDebugNativeFrame::GetIP`) and that code (`ICorDebugFrame::GetCode`), and `ICorDebugCode::CreateBreakpoint` sets it. In six cases it ended where
   .NET's step out ends: a plain call, a recursion (two hits one frame deeper were run on from), a generic method compiled once for `int` and once for
   `string`, a method another thread comes back to, and a lambda that `Array.ForEach` calls, where it ended in the caller with source and the step out
   in the library.
2. **The walks end where a plain step ends** (probe 175): probe 155's program and five methods more, 14 walks, 1,133 steps compared. 1,112 ended
   where .NET's step ends. Of the 21 others:
   - 15 are a step that leaves a `finally` (13), or goes to a `catch` with a filter (2). .NET's step ends inside a statement there, where the
     `finally` comes back to or the handler begins; this one ends at the next statement, one stop less.
   - 6 are a step into code the compiler made, which has no line: an iterator's first method, its `MoveNext` and a method with a closure before their
     first statement, and `get_Current`. .NET's step stops there with no line to show; this one stops at the first statement with a line, or passes.

   Every place with a line at which a walk of .NET's steps stopped, the walk of made steps stopped at too. The first form of decision 4 did not:
   it never stopped at an iterator's second `yield`, because the body is entered there the second time and not at its first statement.

   The statement the thread stands at gets no breakpoint (decision 2). With one, a step over a one-line lambda stopped at each of the library's calls
   of it, where .NET's step does not. No statement of a Debug build looped back to itself: an empty loop body has a statement of its own.
3. **The handler** (probe 175): the handler's method is on the stack when the runtime tells of it. With decision 6 as worded now, the walks from a
   throw ended as .NET's step does for a handler in the same method (22 of 22 steps), in the caller (20 of 22, the two are of the kinds above), and
   two methods up with a `finally` on the way (15 of 15). The first wording, breakpoints in every method on the stack and the next hit as the end,
   stopped in the `catch` of a method the statement had called.
4. **The cost of a step into** is under "What it costs". Taking a breakpoint away when another thread hits it did not make such a step faster
   where the threads call 5,000 different methods, and it would let the stepped thread pass a method it goes into.
5. **Probe 173 with the step as built**, on omega-windows: no wrong run in 300, with .NET's step failing beside it in the same run. Still to do.

Not walked: a Release build, where some statements have no place for a breakpoint (finding 174), and an `await`, which the draft of ADR-022 is
about. Both are walked before the step is called built.

## Consequences

- A step on Windows arm64 no longer leaves a trap that another thread passes silently.
- The lost step of finding 154 cannot happen to a step over or a step out: no step of .NET's is armed. A thread can still get stuck while it passes a
  breakpoint (finding 169).
- Steps there are slower where other threads run the same code.
- DrHook has two kinds of step: .NET's on five platforms, its own on one.
