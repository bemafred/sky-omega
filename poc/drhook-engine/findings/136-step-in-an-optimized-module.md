# Finding 136 — a step in an optimized module ran free, and every test run drew false alarms

**Status:** FIXED 2026-12-21 — on omega (macOS 27.0.1 arm64, .NET 10.0.16).

## What was seen

Probe 121, run after the attach's change (finding 135), drained `UnexpectedHResult 0x80131323` in every session: 1 for each
launched MTP run, 10 for each VSTest host. The operation was `MarkUserCode (ICorDebugModule2::SetJMCStatus)`.

`0x80131323` is `CORDBG_E_CANT_SET_TO_JMC`, "Cannot use JMC on this code (likely wrong JIT settings)". Since line stepping
came (74d614a, 2026-12-15) DrHook marks each module with a PDB as the user's code, and a step over or into is a Just My Code
step. The runtime refuses the marking for an optimized module, and the test libraries from NuGet are optimized and have PDBs.

The false alarms were the smaller part. The snapshot target built Release, driven with DrHook's own tools:

- it stopped at `Program.cs:160`;
- a step over ended at the breakpoint's next hit, at line 160 again, and not at line 161. The reply said "Step 1 complete".

A Just My Code step stops in no module that is not marked, so in an optimized module it ran the target free.

## The change

- A refusal with `CORDBG_E_CANT_SET_TO_JMC` is no anomaly: the module is remembered as optimized. Any other refusal is one.
- A step from an optimized module runs the statement's range as before, but not as a Just My Code step. It ends on the next
  line. A step into can then stop in a library, the framework's included, by ICorDebug's rules; that was not tried.
- `LineSteppingTest.AStepInAnOptimizedModule_StopsAtTheNextLine_AndTheModuleIsNoAnomaly` holds both, on a target that is built
  optimized in every configuration (`DrHook.Engine.IntegrationTargets.Optimized`). It failed before: no stop in 10 s.
- Probe 121 after the change: 15 of 15 sessions as predicted, no anomaly.

A Release build is still a poor target (DRHOOK.md): the JIT moves and drops variables and lines. In the new target, a step
out of a call in optimized code put the next step over at the caller's caller: the address it returned to already belonged to
the next statement.

## Not done

A debugger can ask the runtime, as a module loads, to compile it without optimizations
(`ICorDebugModule2::SetJITCompilerFlags`). A Release build launched by DrHook would then step and show its variables as a
Debug build does, and would no longer run the code it runs in production. That is a choice, not a repair, and it is not made
here.
