# Finding 173 — in async methods, iterators and lambdas DrHook showed the compiler's objects, not the program's variables, and a parameter that a lambda uses with an old value

**Status:** mended 2026-12-27. In every release until then.

## What was seen

Stopped in an async method, `drhook_locals` had one variable: `this`, of a type that the compiler had made. The method's own were inside it,
as `<said>5__2`. A condition on `said` was refused as an unknown name.

A plain method that changes a parameter which a lambda uses was worse, since nothing looked wrong:

```csharp
int first = numbers.Count(n => n > limit);   // limit is 2
limit = 6;
int second = numbers.Count(n => n > limit);  // drhook_locals: limit = 2, and a condition limit == 6 never held
```

Probe 165 runs a program whose lines say which variables are there and what some are worth. Of the 23 lines it had then, 0 were shown as written, on .NET 10.0.16
and on 11.0.1.

## The cause

The C# compiler keeps such variables in fields of classes it makes, and DrHook read a frame's arguments and locals only:

| In the source | Where the compiler keeps it |
|---|---|
| a variable of an async method or an iterator | a field of a state machine, `<said>5__2`; a parameter goes by its own name, `this` as `<>4__this` |
| a variable that a lambda or a local function uses | a field of a closure, `<>c__DisplayClass5_0`, which a local of the method holds |
| a parameter that one uses | copied into the closure at the method's start. The method uses the copy from then on, and the argument keeps its first value |
| what a lambda sees of the method around it | its `this` is the closure; a local function gets it as an argument that has no name, nor a row in the metadata |
| the variables of a query's earlier clauses | the properties of an anonymous object, `<>h__TransparentIdentifier0` |

The compiler's own debugging evaluator looks into the same objects, by rules in its source (`GeneratedNames.cs`; `CompilationContext.cs`, `GetDisplayClassVariables`).

## What DrHook does now

One list says which variables a frame has (`DebugSession.Variables.cs`): what `drhook_locals` and `drhook_expand` show, what a condition and a log message can name,
and the name of a lock in `drhook_threads`. There were three such lists before. It has the variables that are in scope at the line, each by its own name and with
the value the program uses. Those of the method around a lambda have the scope `captured`; a lambda has the ones that are used in one, since the compiler keeps
no others. What the compiler made is still there for whoever asks by its name, such as `arg0`.

| Probe 165, on omega | .NET 10.0.16 | .NET 11.0.1 |
|---|---|---|
| Debug build, lines shown as written | 39 of 39 | 39 of 39 |
| Release build, lines with something untrue | 0 of 31 | 0 of 31 |

`AsWrittenTest` holds both to it, through drhook-mcp's own tools. A condition in a plain method costs what it did, 2.8 ms a hit on omega; in an async method, where none was possible, 4.3 ms.

## Debug and Release builds

They are held to different standards. DrHook is for Debug builds, and there every line must match its source. A Release build comes along whether one wants it or not, since
an installed program is one and so are most libraries. The compiler has taken variables away there, so the demand is that nothing told is untrue. Two
things make that harder:

- A variable and a closure can carry the same number in a Release build's state machine, and the scope the `.pdb` gives for that number is then one of the two's. Such a
  variable is left out.
- In optimized code the closure can be gone while the method still runs. The parameter is then `notAvailable`, and was never seen with its old value.

## Seen on the way

- In a Release build 7 of the test program's 39 lines are never reached (8 of the probe's), and DrHook does not say so. The runtime does: it calls `BreakpointSetError` when it compiles a method in which a
  breakpoint has no place, and DrHook dropped the call. Mended as [finding 174](174-a-breakpoint-without-a-place.md).
- The test project's optimized program was built in the Debug configuration, where the compiler keeps a place to stop at every statement. All 39 lines were reached, and the test said nothing of a
  real Release build. It is built as one now.
