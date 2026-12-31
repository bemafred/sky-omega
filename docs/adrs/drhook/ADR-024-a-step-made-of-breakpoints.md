# ADR-024: A Step Made of Breakpoints — on Windows arm64 DrHook Steps Without .NET's Step

**Status:** Accepted — 2026-12-28. Martin asked for it the same day ("Let's make it work"), after
[finding 177](../../../poc/drhook-engine/findings/177-a-step-among-threads-ends-the-program.md), and approved it that evening. The step over,
the step out and the step into are built (2026-12-29). What was to be shown before it is built is shown (probes 174 to 177), and decisions 2 to 6
and 8 are worded by what that showed: 5 and 8 were changed while the step was built, and 4 says what the step into is as built.
[ADR-022](ADR-022-a-step-follows-the-call.md) (a step at an `await`) and [ADR-023](ADR-023-an-evaluation-runs-alone.md) (an evaluation that runs
alone) were accepted on 2026-12-31.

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
   methods). They are set in every module that is loaded and has a PDB, and in one that loads while the step is under way: a statement
   may load the code it calls. The stepped thread's hit at one is the step's end in whatever frame it comes: the method may be called
   by a library that the statement called. At the statement the thread stands at it is the end only in a deeper frame, which is the method
   calling itself. In a Debug build a method's first statement is its opening brace, and that is where the step ends.
   **Code that DrHook runs for an evaluation is not stepped into.** While the step is under way a breakpoint's condition or log message
   may be evaluated on the stepped thread, and the getter it calls has a first statement too. A hit under an evaluation's frame, above the
   frame the step began in, is not the step's. This is the costly one, see "What it costs".
5. **Every other hit is run on from, without a limit.** Another thread's hit, and the stepped thread's in a deeper frame of the same method (a
   recursion), stop the program, are judged, and the program runs on. ADR-021's limit of 10 goes: there is no step of .NET's to fall back on.
   **In a recursion one breakpoint is kept.** The stepped thread's first hit in a deeper frame shows that the statement it steps over made a call
   that came back into the method. Until that call returns no statement can be the step's end, so their breakpoints are taken away for one at
   the address the step's own frame stands at. They are set again when the thread is back there, or when the runtime tells of a handler
   (decision 6). The program then stops once for each call below, as it returns, and not at each of their statements.
6. **An exception that leaves the frame.** When the runtime tells that it has found the handler for an exception on the stepped thread, DrHook adds
   breakpoints at the statements of every caller with source of the method the step began in. If the handler is in one of them, the step ends at
   its first statement, or before it in a `finally` that runs on the way, as a plain step does. The breakpoints set before stay, and so does the rule
   of decision 1: a handler in a method the statement called is none of the step's. A step that begins while an exception is on the thread, in a
   `finally` or a `catch`, has those breakpoints from its start: the runtime tells of the handler once only.
7. **A step that has nowhere to stop** (the method ends, and no caller has source) lets the program run, as .NET's does.
8. **Beside the user's breakpoints**: the stops queued at one place are one stop, and the user's breakpoint names it, as in ADR-021 (decision 5).
   **The step's breakpoints stay set until the step ends.** A stop that is told to nobody, such as another thread's caught exception or a
   breakpoint whose condition is false, leaves them where they are, also while a condition or a log message is evaluated: a hit meanwhile is
   judged as any other. They are taken away when the step ends, when a stop is told to the caller (a pause too), at a detach and the session's
   end. The session's own halt during an evaluation (ADR-023) is told to nobody, and leaves them. Until 2026-12-31 every pause took them away,
   and such a halt set them again at once: a hit the stepped thread had come to was then lost, and the step ended a statement later
   (omega-windows: 2 of 10 runs of a step beside evaluations that are each halted at once, none of 30 with them left in place).
   They are in no list and no reply. As accepted, this decision took ADR-021's rule over and took them away at every stop, to set them again
   when the program ran on. A guard may be lost so, for .NET's step is beside it. Here the step itself was lost: see "What was shown", 6.
9. **Only on Windows arm64**, on every such machine, as a class of its own chosen when the session starts. Elsewhere .NET's step stays: it has not failed
   there, and a step made of breakpoints stops the whole program at every hit of another thread.
10. **Tested on every platform.** The tests can choose this step on any platform, as they chose the guards, and .NET's step alone on
    Windows arm64.
11. **ADR-021 is superseded by this one when the step into is built.** It is built, and ADR-021 is Superseded (2026-12-29). The guards are
    out of the code: the guard class, its tests, the stop's `StepEndedByGuard` and the anomaly of that name. Where a step is not made of
    breakpoints on Windows arm64, in a method with no source or on a thread with no frame, it is .NET's with nothing beside it, as it was
    in effect: a guard was set at the statements of the method stood in, and such a method has none.

## What it costs

- **Every hit of another thread is a stop of the whole program.** In probe 173 a run of 30 threads took 2.2 s this way, where .NET's own
  step took 1.3 s. A program whose other threads are busy in the stepped method runs slowly while a step is under way. It still runs right.
- **A step into sets a breakpoint in every method with source.** In a program of 5,000 methods that is 0.4 s for each step into on omega-windows
  (0.19 s to set them and 0.21 s to take them away, about 0.08 ms a method), 0.35 s on omega-ubuntu and 0.16 s on omega, where .NET's step takes
  3 to 20 ms (probe 176). And while such a step is under way, a thread that goes into any method of the program's is a stop: 30 to 55 ms each on
  omega-windows. A step over 20 ms of the library's work took 1.2 to 2.1 s there with four threads that call methods as fast as they can, and
  0.4 to 1.0 s with four that call one each millisecond. It ended every time.
  These were measured with the probe's own step, before decision 4 was built. The step as built costs the same: on omega 0.15 to 0.19 s
  for each step into, and 1.3 s for the step beside four fast threads, with 80 stops run on from, as the probe's own; on omega-ubuntu
  0.33 to 0.43 s and 1.0 s; on omega-windows 0.37 to 0.41 s, and 1.6 to 1.8 s beside the four fast threads with 30 to 41 stops run on
  from, where .NET's step took 50 to 54 ms. So a stop beside busy threads costs what the runtime takes to stop them and let them go, about 30 ms on omega-windows and 14 ms on
  omega, and not the way the hit is judged. The first step into of a session is slower, since the runtime sets a breakpoint in a method
  for the first time: 1.8 s on omega, 0.8 s on omega-ubuntu and 0.5 s on omega-windows.
- **A step over costs what DrHook's step cost there with ADR-021's guards**: 38 to 44 ms in a method of 300 statements against 42 to 49 ms,
  and 9 ms against 10 ms in one of 60 (probe 175).
- **A step over a recursion stops the program once for each call below** (probe 178). Over a call 400 calls deep that is 400 stops: 0.7 s on
  omega-windows, where .NET's step takes 21 to 25 ms, and 3.3 s on omega. At 100 deep it is 0.05 to 0.07 s on omega-windows. The time grows
  faster than the depth, since each hit is judged by counting the thread's frames. Before decision 5 kept one breakpoint it was 1,600 stops
  and 12 s on omega.
  Nothing takes this away: a breakpoint has an address and no frame, and a trap that tells frames apart inside the program is .NET's step.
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
  exposed as a step over is today. DrHook cannot tell the two apart beforehand. This is how a step into was until decision 4 was built.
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
5. **Probe 173 with the step as built**, on omega-windows, 300 runs of each, half on .NET 10.0.16 and half on 11.0.1, by turns: the step over made
   of breakpoints, no wrong run; .NET's step alone, 23 wrong, each with the fatal error 0x80131506. The step out made of a breakpoint: no fatal
   error in 3,800 runs, where .NET's step out had it in 5 and 6 of 100 (finding 177). In one of the 3,800 a step out was answered with a
   condition-error stop in place of its end, and the program then ran to its end. That is not explained: it did not come again in 3,500 runs
   that tell what such a stop said, nor in 1,000 on omega. A hit told for a thread that has moved on would explain it. With no step under
   way that was not seen: a breakpoint whose condition is never true, hit 420,000 times by 30 threads in 140 runs, gave no such stop.
6. **Among other threads' stops** (probe 177): the main thread steps over 30 statements, lap after lap, while four threads make stops that are told
   to nobody. With decision 8 as accepted, 8 of 62 steps ended a statement late while the four threw and caught exceptions, and 2 of 261 while
   they passed a breakpoint whose condition calls a getter; .NET's step, 0 of 290 in each. The stepped thread was at its breakpoint when another
   thread's stop took it away, and passed it without a hit, which is what probe 172 had shown of any breakpoint that is removed and set again.
   With the breakpoints left set: 0 of 290 in every case on omega, omega-ubuntu and omega-windows, on .NET 10.0.16 and 11.0.1, and 0 of 1,160
   in every case on omega.
7. **The step as built** walks probe 175's program as the probe's own step did: the 13 walks of steps over differ from .NET's in the same 12
   steps, on all three machines and both versions.
8. **A Release build** (probe 175 built for Release, omega): every walk reached its end. The step stops at the statements that have a place in the
   compiled code, and passes the others (finding 174). .NET's step is no measure there: in optimized code it is not a Just My Code step
   (finding 136), and it also stops where the code has no line, 136 times against 54 in the first walk.
9. **An `await` whose task is not done**: the step over it ends in the caller with source, at the statement that called, on the same thread.
   .NET's step ends in the method the compiler made to start the async one, which has no line. Neither goes on to the statement after the
   `await`, which [ADR-022](ADR-022-a-step-follows-the-call.md) is about.

10. **The step into as built** (probe 175): of its walk's 482 steps, 473 ended where .NET's step into ends, on all three machines and both
    versions. Of the 9 others, 6 are of the second kind under 2, where .NET's step ends at the first instruction of code the compiler
    made, with no line (an iterator's first method, its `MoveNext` three times, the method that gives its enumerator, and a method that
    begins by making a closure): this one ends at the first statement with a line, or at the next statement. The other 3 are of the first
    kind, a `finally` twice and a `catch` with a filter. The walk has 483 stops where .NET's has 594.
    *Since 2026-12-31* a step of .NET's that ends in such code of a method that has lines goes on to the next statement too (a method
    that begins by making a closure, a `MoveNext`), so the two steps end at one place there. A method with no line at all is
    [ADR-022](ADR-022-a-step-follows-the-call.md)'s.
    Probe 173 on omega-windows, 300 runs of each by turns: the step into made of breakpoints, no wrong run; the step over and the step
    out, none; .NET's step alone, 29 wrong, each with the fatal error.
    Two things were found by tests and are in decision 4. A getter that a breakpoint's condition calls was stepped into, when the
    condition was evaluated on the stepped thread while the step was under way; and a module that loaded during the step had none of the
    step's breakpoints, so that a step into a program started by reflection, which .NET's step ends in, did not end.

## Consequences

- A step on Windows arm64 no longer leaves a trap that another thread passes silently.
- The lost step of finding 154 cannot happen to a step in a method that has source: no step of .NET's is armed. A thread can still get stuck
  while it passes a breakpoint (finding 169).
- Steps there are slower where other threads run the same code.
- DrHook has two kinds of step: .NET's on five platforms, its own on one. The third, .NET's with guards beside it (ADR-021), is gone.
- A step in a method with no source on Windows arm64 is still .NET's, of one instruction. There the fault of finding 177 and the lost step of
  finding 154 can still happen, and nothing says so when they do.
