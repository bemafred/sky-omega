# ADR-022: A Step Follows the Call, Not the Thread — Stepping in Async Methods

**Status:** Accepted — 2026-12-31, with the bit of "What it writes in the program's memory" allowed and Release builds left
unpromised until they are measured. A prototype is built and measured on a branch of its own; nothing of it is in the product
yet. What has to be closed before this is Completed is listed under "Open questions".

## The question

A step over an `await` that has to wait does not end at the next line, and a step into, out of or past the end of an async
method does not end where one looks for it. What should these steps do, and what may DrHook do in the program for it?

## The principle

A step follows the program's logical flow. In synchronous code that flow is the thread's, and the stack records it: the frame
below is the one that waits, and it was there before the call began. In async code the flow is the call's. The call lets go of
its thread at an `await` and goes on later on any thread, and who waits for it is settled late: when someone fetches its result.
A step that follows the thread there follows something else than what the code says. (Stated by Martin at the acceptance,
2026-12-31.)

.NET's two "contexts" do not name that flow. `ExecutionContext` is inherited by everything a call starts, and
`SynchronizationContext` says where a call goes on, not which call it is. The object the compiler makes for each call does.

## Context

[Finding 175](../../../poc/drhook-engine/findings/175-a-step-at-an-await.md) has the measurements. In short:

- 12 of 19 cases go wrong every time, on every platform, since DrHook steps by line (1.10.2).
- The compiler makes a method of its own of an async method's code, `MoveNext`. It returns at an `await` that has to wait and
  is called again later, maybe on another thread. A step belongs to one thread, .NET's and the one DrHook makes of breakpoints
  on Windows arm64 ([ADR-024](ADR-024-a-step-made-of-breakpoints.md)) alike, and knows none of this.
- DRHOOK.md says what to do meanwhile: set a breakpoint on the line one wants. With several calls at once that also needs a
  condition that picks the call.

## Decision

### What the user sees

1. **A step over an `await` ends at the next statement of the same call,** whichever thread runs it then, and however many
   other calls of the method run at once.
2. **A step over the end of an async method, and a step out of one, ends where whoever waited for the call goes on.** When the
   framework waited (`Task.WhenAll`, `ContinueWith`, a `StreamReader` over the program's stream), it ends in the program's code
   that this leads to.
3. **A step into an async method or an iterator ends at its first line.** A step into the call that ends another's wait, such as
   `SetResult`, ends where that other one goes on.
4. **While the call waits, the program runs.** If what it waits for never comes, the step does not end, as when a method one
   steps over does not return. A breakpoint, an exception or a pause then stops the program, and the step is given up.

### How

5. **A method without lines is not the program's code** (`ICorDebugFunction2::SetJMCStatus`), told to .NET when its module loads.
   The compiler puts such methods beside every async method, iterator and lambda.
6. **At an `await` DrHook sets two breakpoints of its own:** where the method leaves, and where it goes on. The `.pdb` names both.
   Which call it is, is told by the object the compiler makes for each call.
7. **The end of a wait is where the result is fetched.** Whoever waited does that, and is then above on that thread's stack: a
   step out goes there. So DrHook needs not know who waits, which can change until the last moment. It stops at the fetch:
   - of a task, by the mark .NET has for debuggers: when a wait for a marked task ends, .NET calls
     `Task.NotifyDebuggerOfWaitCompletion`, a method that does nothing and is there to hold a breakpoint;
   - of what is no task, an async iterator's next value or a pooled call's result, by a breakpoint on its `GetResult`.
8. **When the framework fetched the result, the step goes on into the framework's call** in the same way, and also ends in the
   program's code that this call runs itself.
9. **It stands around the session's step, whichever that is.** Where the step is .NET's, the steps of decisions 7 and 8 are
   .NET's. Where it is made of breakpoints (ADR-024), they are made of breakpoints too: the way from the framework's code to the
   program's is a breakpoint at every way into a method with source, and one where the nearest caller with source stands.
10. **No code of the program is run for a step.**
11. **Nothing is left behind.** The breakpoints and marks are taken away when the step ends, at every stop that is told, and when
    the session ends.

### What it writes in the program's memory

One bit: the mark of decision 7, `0x10000000` in `Task.m_stateFlags`. .NET made it for this, and its comments say so. The program
cannot see it through any public member, and it changes nothing the program does: a wait that ends calls an empty method. Should
the debugger die while a task is marked, the first wait for it that ends takes the mark away.

It is the first thing DrHook writes in a program's memory besides .NET's own breakpoints, and what an evaluation the user asks for
does. It was asked at the acceptance, and is allowed.

## Alternatives

- **Only read: find who waits, and set a breakpoint where that one goes on.** The second version of the prototype. It fails when
  nobody waits yet: a call can end between the `await` that starts it and the caller's own wait. It also has to know every way the
  framework joins one wait to another. The end of the wait needs neither.
- **Leave it, as documented.** The step is then wrong in the most common kind of .NET code, and mostly without a word: the stop
  has a stack, only not the one that was asked for.
- **Follow the thread, and stop in whatever of the program's code comes next.** That is what happens today, and with several
  calls at once it shows another call's variables.

## What it does not cover

- **Runtime async.** .NET 11 can compile async methods without `MoveNext`. A program gets that only when it asks for it
  (`Features=runtime-async=on`; SDK 11.0.101 does not by default, checked). .NET 11's own library uses it, and there the prototype
  works. In the program's own methods steps stay as they are.
- **A wait that is ended on another thread through an object of the program's own,** such as a `TaskCompletionSource` whose result
  another thread sets after the stepped call has ended. Nothing in .NET ties the two together. The step then has no end, and the
  program runs on (decision 4).
- **Compilers other than C#'s.** Visual Basic and F# are not looked at.
- **It leans on names of private fields in .NET:** `m_stateFlags`, `m_task`, `m_continuationObject` and four more. .NET says at some of
  them that debuggers depend on the name. Where one is missing the step is the plain one, as today. A test on every .NET version
  in CI has to say so when a name changes.

## Open questions

1. **The bit in the program's memory** (decision 7 and "What it writes"). *Decided 2026-12-31: allowed.*
2. **Windows arm64, one case of 44: a step over the last brace of an async iterator has no end.** There a step is made of
   breakpoints (ADR-024), and it ends where the nearest caller with source stands. Here that caller is the iterator's own earlier
   call, in code the compiler added: it gave a value, and whoever reads the values ran inside that. The step from there has no
   statement left and no caller with source, so nothing ends it, and the program runs on. .NET's step ends at the next of the
   program's code that the thread runs, and the prototype takes it from there (traced on omega). *Proposed:* ADR-024's step does
   the same when its method is left for code without a line. It then has to know that the frame it began in is gone; the depth of
   the stack does not say so, for the next code is entered deeper than that frame was. To be built and measured on omega-windows
   before this ADR is Completed.
3. **A Release build.** Probe 169's cases were run once against a program built for Release: about as many were right as without
   the prototype, others ended elsewhere, and some did not end. The Release variants of the probe themselves did not run to their
   end (`RESULT(2)`), so there is no count to give. *Decided 2026-12-31:* debugging optimized code is not promised by this ADR, and
   DRHOOK.md says so, until it is measured. It is measured before this is Completed.
4. **A step that goes into code that forces garbage collections, on .NET 10.** Probe 169's case `collected` went wrong in 10 of 20
   runs alone on omega with .NET 10.0.16, and in none of 20 with .NET 11.0.1. It is not the prototype's: the same program, with one
   line breakpoint and no step, on `develop` itself, did not stop in 10 of 50 runs on .NET 10.0.16, and ended in 40 of 40 runs
   without a debugger. Its cause is not known. It is looked for on its own, with probes (2026-12-31), and is a finding of its own to make.
5. **A mark that stays for a while.** Twice in the evening's runs of probe 170 the program counted one task still marked after the
   stepped call had ended, where the step had been given up before: after a pause and a resume on omega (.NET 11.0.1), and after a
   detach on omega-windows (.NET 10.0.16). At the program's end none was marked. Taking the mark away is known to be refused now
   and then (`AsyncCall.Mark`, HRESULT `0x80004005`, seen once in probe 169's case `collected`); whether that is what happened here
   is not known. .NET takes the mark away itself when the wait ends, and it did.
6. **What a step from the framework's code to the program's costs on Windows arm64.** It sets a breakpoint at every way into a
   method with source. In the traced runs that took about 20 ms each time. Not measured in a program with many methods.

## Evidence

The prototype is the branch `prototypes-on-develop` (`ea1f0d00`) of a scratch clone on omega: `develop` of 2026-12-30 with both
prototypes, this one and ADR-023's. The probes are in the repository; the prototype's code is not. Each probe steps through a program written for it and
compares where each step ends with the place its script names; it was run twice on each machine and each runtime.

| | omega, macOS arm64 | omega-ubuntu, Linux arm64 | omega-windows, Windows arm64 |
|---|---|---|---|
| The step | .NET's | .NET's | made of breakpoints (ADR-024) |
| Probe 168, where a step ends in methods without lines, 19 cases | 19 and 19 | 19 and 19 | 19 and 19 |
| Probe 169, a step follows the call, 44 cases | 44 and 44 | 44 and 44 | 43 and 43 (open question 2) |
| Probe 170, what a step meets on its way, 53 scenarios | 53 and 53, but for one scenario in one run (below) | 53 and 53 | 53 and 53, but for one run on .NET 10 (below) |

The numbers are for .NET 10.0.16 and 11.0.1, which did not differ except where said.

- **Without the prototype** 12 of probe 168's 19 cases go wrong every time, on every platform
  ([finding 175](../../../poc/drhook-engine/findings/175-a-step-at-an-await.md)). Probes 169 and 170 were written for the prototype
  and have no count without it.
- **Windows arm64 needed three mends,** each read from a trace of the prototype (`DRHOOK_PROTOTYPE=1`), and they belong to ADR-023
  and to decision 9 here: a kept stop is judged once; a step that has reached its end has reached it while its thread stands; and a
  way into an async method is also where one of its awaits goes on. Before them probe 169 was wrong in 3 of 44 cases there and
  probe 170 in 20 to 23 of 53 scenarios.
- **The one scenario of probe 170 that went otherwise on omega** is not the prototype's: a breakpoint's hit was told for a thread
  that stood elsewhere, an idle thread of the pool. The check that `develop` has since 2026-12-30 said so. The scenario's condition
  reads a local and runs no code. It was seen in two of the probe's eight runs on omega that evening. A probe of its own (180) then
  showed it on plain `develop` with no step, no evaluation and no prototype: one of 144 sessions, on
  .NET 11.0.1, with both virtual machines idle. Later runs of that probe showed it on macOS, Linux and Windows arm64 with .NET 10.0.16
  and 11.0.1, about once in 100 to 800 sessions: the hit is real and is its own thread's (the session's count equals the program's,
  in all and for each thread), and it is told after that thread has run on. It is the same as the one unexplained stop on
  omega-windows of 2026-12-29. Its cause is in .NET's runtime, which can pass a thread over when it stops the program for the debugger
  (finding 179); it has nothing to do with this ADR's step.
- **The one run on omega-windows** had the mark of open question 5 in its scenario "detach, ended", and the probe itself then failed
  to open its own file, which the detached program still held: one scenario of that run was not run.
- The answers are kept on omega under `~/diag/proposals-out/`, the traces beside them.

## What building it takes

1. Methods without lines, and where a step ends that goes into, out of or through them (decisions 3 and 5).
2. The `await` itself (decision 6).
3. The end of a wait (decisions 7 to 9), with this ADR's bit.
4. Tests on all six platforms from probes 168 to 170, one that fails when a name in .NET changes, and DRHOOK.md's paragraph on async
   code rewritten.
