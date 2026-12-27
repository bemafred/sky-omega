# Finding 174 — in a Release build a breakpoint could be "added" and never stop the program, with nothing said

**Status:** mended 2026-12-27. In every release from 1.8.1 to 1.12.0, and in 1.13.0's previews.

## What was seen

Some lines of a Release build were never reached (finding 173, "Seen on the way"). DrHook had said that the breakpoint was added, and the program ran past it to its end. Whoever reads
that concludes that the code did not run.

Probe 167 debugs a program that counts for itself how often a marked statement runs, and compares that with the hits. A Debug build has them all. In a Release build, before the change:

| The marked statement | Runs | Hits | The runtime said | DrHook said |
|---|---|---|---|---|
| `return y;`, whose value is on the evaluation stack already | 3 | 0 | no place, once | added |
| the same, breakpoint set after the method had run | 3 | 0 | refused it | refused, with two reasons to choose from |
| in a small method called from a hot one | 2,400 | 1,300 | nothing | added |
| the same, set when the caller was hot already | 200 | 0 | nothing | added |
| a value nobody uses, in a method that becomes hot | 400 | 111 | no place, once | added |
| the same, set when the method was hot already | 50 | 0 | nothing | added |

A logpoint would have gone silent in the middle of its log.

## The cause

The runtime binds a breakpoint when it compiles the method, and only where the compiled code has a place at that very statement. In a Debug build every statement has one.

- **When it compiles a method in which a breakpoint has no place, it says so,** with `ICorDebugManagedCallback::BreakpointSetError`. DrHook dropped that call. A hot method is compiled again,
  optimized, on a thread of the runtime's own, and the call comes then too.
- **Of a method compiled already, it refuses the breakpoint** (`CORDBG_E_UNABLE_TO_SET_BREAKPOINT`, 0x80131345), but only if no version of its code has the place. If an older version has it, the
  breakpoint is accepted, and nothing says that the newer one lacks it.
- **Of a method built into its caller, it says nothing.** The caller's code has no place in the small method.

The first hypothesis was that the runtime says so in every case, so that passing it on would be enough. The three rows where it said nothing proved that wrong.

## What DrHook does now

- **The runtime's word is a stop, `breakpointWithoutPlace`,** once for each breakpoint. The code just compiled has not run yet, so a breakpoint set then is in time for its first run. The reply names
  lines near it that have a place. On the runtime's own thread the stop names no thread, as a Pause does.
- **A refusal says why,** and names such lines too.
- **A breakpoint in a module that may be optimized says `mayBeOptimized`** where it is set and in `drhook_break_list`. That is all that can be told of a method built into its caller. Where a wait
  ends and such a breakpoint was never hit, the reply says that this does not mean that the code did not run.
- **The way to have every hit is told:** launch with `DOTNET_JITMinOpts=1` and `DOTNET_ReadyToRun=0` in `env`. A breakpoint in a program launched so has no such note.

| Probe 167, .NET 10.0.16 and 11.0.1 | Cases | Hits missed | Missed and not told |
|---|---|---|---|
| Debug build | 16 | in none | 0 |
| Release build | 16 | in 12 | 0 |
| Release build, both settings | 16 | in 4 (`return y;`, told) | 0 |
| Compiled ahead (ReadyToRun) | 16 | in 12 | 0 |
| Compiled ahead, the first setting alone | 16 | in 8 | 0 |
| Compiled ahead, both settings | 16 | in 4 (`return y;`, told) | 0 |

The counts are the same on omega (macOS), omega-ubuntu (Linux) and omega-windows, all three arm64. Each line that DrHook named got a breakpoint too, and was hit at every run that followed.

## Three things that were nearly told wrong

- **Lines named after a method is compiled again.** The runtime accepts a breakpoint that any version has a place for. Of the lines it accepted then, one was hit once in 311 runs, by the last run
  of the old code. So no line is named there.
- **A line with several statements,** such as a `for`. One of them had a place, and not the one where a breakpoint at that line stands. A line is asked now as `drhook_break_source` would bind it.
- **One setting instead of two.** `DOTNET_JITMinOpts=1` gave 2,400 hits of 2,400, so the note was left out for programs launched with it. In a program compiled ahead for the runtime it runs on, the
  same setting gave 0 of 2,400, since that code is optimized when the program is built. The first check had missed it: it ran on .NET 11, which does not use code compiled ahead for .NET 10.

## Tests

`WithoutPlaceTest`, through drhook-mcp's own tools, launched and attached. Its first three tests were run against the code before the change, and failed there: twice with `processExited` where the stop is
expected, once for want of `mayBeOptimized`. `AsWrittenTest` now asks of a Release build too that each of the 39 marked lines is reached or told; seven were neither.

## Not known

- Which lines have a place in the newest code of a method that was compiled several times. ICorDebug gives one version of a method's native code, and does not say which.
