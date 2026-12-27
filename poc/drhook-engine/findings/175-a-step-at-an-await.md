# Finding 175 — a step at an `await`, into an async method or out of one does not end where one looks for it

**Status:** open, seen 2026-12-27. In every release since DrHook steps by line (1.10.2, 2026-12-15). DRHOOK.md says what to do meanwhile.

## What was seen

1.12.0's notes say that line stepping had not been observed in async methods, iterators and lambdas. Probe 168 observes it: a Debug build with 19 cases, each a script of steps and the places where
they should end. 12 go wrong every time and one now and then, on omega, omega-ubuntu and omega-windows alike, with .NET 10.0.16 and 11.0.1.

| The step | Where it ended |
|---|---|
| over an `await` whose task is not complete | in `Cases.YieldsAsync`, a frame without a line |
| the same, with eight calls of the method running at once | in 3 of 6 runs on a line of another call, whose variables are then the ones shown |
| into an async method, or into an iterator | in `Cases.InnerAsync`, `Cases.Numbers`: frames without a line |
| out of an async method | in the framework: `AsyncMethodBuilderCore.Start` before its first wait, `ExecutionContext.RunInternal` after it |
| out of a lambda that the framework calls, `numbers.Count(n => …)` | in `Enumerable.Count` |
| over the end of an async method that has waited | nowhere: the program ran to its end |

A frame without a line is a bad place to be in: a step there is one IL instruction.

These go right: an `await` whose task is complete, `foreach` over an iterator, out of an iterator, a lambda that the program calls itself, and a line that throws to a `catch` in the same method.

## The cause

The compiler makes two methods of an async method. The one with its name only starts the other, `MoveNext`, and has no lines. `MoveNext` returns at an `await` that has to wait, and is called again
later, maybe on another thread. The runtime's step belongs to one thread and knows none of this. From its source (`debug/ee/controller.cpp`, v11.0.1):

- **DrHook marks a whole module as the program's code,** also the methods without lines that the compiler put there. So a step ends in them.
- **When a step over leaves its method, and the caller is not the program's code, the runtime goes one frame up and then stops in whichever of the program's methods the thread runs next**
  (`DebuggerJMCStepper::DetectHandleNonUserCode`). On a thread of the pool that can be another call.
- **DrHook's step out goes to the caller, whoever it is.** It is not made as a step in the program's own code, as steps over and into are.
- **Whoever awaits an async method goes on inside the last statement of the one that ends.** The stack shows it: `CallsAsync` runs on top of `InnerAsync`'s last line, below it
  `Task.RunContinuations`. A step over that line runs through all of it, and here that was the rest of the program.

## What there is to build on

Read in the sources, not tried:

- The `.pdb` says for each `await` where the method leaves and where it goes on, and the place it leaves at is before anyone can wake it. So a breakpoint where it goes on is set in time.
- In a Debug build each call of an async method has an object of its own, by which one call is told from another.
- The runtime can be told of a single method that it is not the program's code (`ICorDebugFunction2::SetJMCStatus`).
- .NET has a method for debuggers to put a breakpoint on: `Task.NotifyDebuggerOfWaitCompletion` is called when a wait for a task ends, if the task is marked for it. The mark is one bit in the task.
