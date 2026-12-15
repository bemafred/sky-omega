# Finding 127 — a step was one IL instruction, not a line; now it runs to the next line of the user's code

**Date:** 2026-12-15
**Status:** **FIXED** in `74d614a`.

## The question

Through drhook-mcp on the Snapshot target, a `drhook_step_over` from `Total += contribution;` stopped on the same
line. `Interop/Stepping.cs` armed every step over or into with `ICorDebugStepper::Step`, one IL instruction; its
header said "v1 is IL-granularity … source-line stepping needs PDB line mapping (a later refinement)". The step tools
promised a line ("Step over the current line"). netcoredbg, which DrHook drove until 1.8.1 (`ba9d8ca`, 2026-05-23),
stepped by line; the switch to DrHook.Engine left line stepping undone, and nothing tracked it. Martin: "Linestepping
should work. And fixing docs rather than implementation? A strange choice. I think we missed/forgot implementing
things."

Probe 127 asked where a step over, into and out lands once a step over or into runs over its statement's IL range
(`StepRange`) instead.

## What was run

[`127-line-stepping-smoke.cs`](../127-line-stepping-smoke.cs): the Snapshot target, a breakpoint at `SNAPSHOT_HERE`
in `Worker.Compute`, then 18 steps, each printed with its reason, top two frames and time:
- over to the end of `Compute` and back into `Main`'s loop;
- into on `worker.Scan(alphabet.AsSpan(0, …))`, whose call first calls the framework's `AsSpan`, which has no PDB;
- over and out of what that reached;
- round the loop's `for` header;
- into the next call, and out.

omega (macOS 27.0.1 arm64, .NET 10.0.9), against the engine as each change was made:

| Engine | What the steps did |
|---|---|
| `5b0c06b` (`Step`, one IL instruction) | Five steps over stayed on line 89. The step into moved to line 90. |
| `StepRange` over the statement | Over: 89 → 90 → 91 → 92 → `Main` 73 → 74. Into on 74 stopped in `MemoryExtensions.AsSpan` (no PDB), and each step over there was one IL instruction: nine to get out. |
| … with `SetJMC(TRUE)` | `SetJMC` failed `E_INVALIDARG` on every step, and the steps went on as before (an `UnexpectedHResult` anomaly each). |
| … with the unmapped-stop mask cleared first | Into on 74 passed over `AsSpan` to `Worker.Scan` 98. The `for` header stopped three times on line 71. |
| … with the method's hidden code in the ranges (`74d614a`) | Every step lands where an IDE's would: over 89 → 90 → 91 → 92 → 73 → 74; into `Scan` 98 → 99 → 100 → 74 → 75 (60 ms: the target's `Thread.Sleep(50)`) → 76 → 71 → 71 → 72 → 73 → 74; into `Scan` 98; out to 74. |

Records: [`127-line-stepping/`](127-line-stepping/), one file per run.

## What it means

- **A statement's range.** A Portable PDB lists a method's sequence points by IL offset. A step over or into from an IL
  offset runs `StepRange` over `[the sequence point at or before it, the next one)`, or to the end of the method's IL
  after the last one (`ICorDebugFunction::GetILCode`, `ICorDebugCode::GetSize`). From a method's last line the step
  leaves the range by returning, and stops on the line that called it, mid-statement, as an IDE does.
- **Hidden code.** `Main`'s `for` header has three sequence points: `beat++`, `beat <= 600`, and a hidden one at
  IL_0227, the branch back to the body. A step that ends there showed line 71 a third time: a hidden point maps to the
  line before it. `StepRange` takes several ranges, so a step also runs through every hidden sequence point's code in
  the method, and ends only on a statement with a line. No state and no second step are needed.
- **Just My Code.** Without it, a step into reaches the first method called, the framework's included, and in a frame
  with no PDB the session has no statements to step by. A JMC stepper (`ICorDebugStepper2::SetJMC`) stops only in
  modules marked as the user's (`ICorDebugModule2::SetJMCStatus`). DrHook marks a module with a PDB at its load.
  `CordbStepper::SetJMC` refuses while the stepper's unmapped-stop mask has any bit set ("Can't have JMC and stopping
  with anything else", `debug/di/breakpoint.cpp`, release/10.0); a new stepper's is `STOP_OTHER_UNMAPPED`, so it is
  cleared to `STOP_NONE` first. The first JMC run failed `E_NOINTERFACE` on a wrong `ICorDebugStepper2` IID, written
  from memory; the IIDs and slots are now `cordebug.idl`'s, release/10.0.

## The fix (`74d614a`)

- `SymbolReader.StepRanges`: the statement's range and the hidden code's.
- `DebugSession.StepRangesOf`: those ranges for the thread's active frame. The resume handler asks for them when it arms
  a step over or into, on the pump's thread, with the process synchronized.
- `Stepping.Arm`: `StepRange` with the ranges as a JMC step, or `Step` when the frame has no PDB. It returns the
  HRESULT; a failure is an `UnexpectedHResult` anomaly, not a silent free run.
- `DebugSession.MarkUserCode`: at each module's load, a module with a PDB is the user's code.
- The step tools' descriptions, DRHOOK.md and ADR-018 say what a step does now.

`LineSteppingTest` walks three paths of the probe's: over to the end of `Compute` and back; into past `AsSpan` and out;
the `for` header. `SymbolReaderTests` tests the ranges on the test assembly's own PDB. With the engine of `5b0c06b`
put back in a commit of a scratch clone only, all three integration tests fail. At `74d614a`, `DrHook.Engine.Tests`
had 256 passed and 3 skipped, and `DrHook.Engine.IntegrationTests` 42 passed and 1 skipped.

## Not observed

Async methods and iterators (their state machines' hidden code), lambdas, a step during which an exception is thrown,
a step into a method whose first sequence point is hidden, a step out with JMC (not set: `StepOut` stays as it was), a
library that ships a PDB but is optimized (marked as the user's code all the same), and what a step does while other
threads run, which is ADR-018's question 3.
