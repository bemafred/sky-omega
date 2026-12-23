# Finding 141 — a breakpoint set in a running target could be lost, and setting it could crash the debugger

**Status:** fixed 2026-12-23. DrHook audit 2026-12-15, item 20. It is in 1.11.0, and by the code in 1.9.0 to 1.10.1 too.

## What was seen

After a `drhook_continue` that does not wait, the target runs, and drhook-worker watches it between your requests. A
`drhook_break_source` sent then set its breakpoint while the target ran, and the callback pump worked beside it on a thread of
its own. Probe 141 loads small modules one by one and sets a breakpoint in each module's file as it loads.

Three processes of 10 runs of 100 modules each on every machine, and six on omega after the fix; .NET 10.0.16:

| | Before: lost | Before: crashed | After: lost | After: crashed |
|---|---|---|---|---|
| omega (macOS arm64) | 65 of 3,000 | 0 of 3 processes | 0 of 6,000 | 0 of 6 |
| omega-ubuntu (Linux arm64) | 25 of 1,000, in the runs that ended | 3 of 3 | 0 of 3,000 | 0 of 3 |
| omega-windows (Windows arm64) | 40 of 1,000 in the process that did not crash | 2 of 3 | 0 of 3,000 | 0 of 3 |

- **Lost:** the reply said `pending`, "it binds when a module built from that file loads". The module had loaded, its code ran, and
  the breakpoint never bound. Set again, every one bound at once.
- **Crash:** the debugger's process ended, in the walk through the modules on the thread that set the breakpoint: on Windows an
  access violation in `RuntimeNavigation.Drain`, called by `FindModule`; on omega once, with an earlier form of the probe that called the
  engine directly, `SIGSEGV` in `CHashTable::FindNextEntry`, called by `CordbHashTableEnum::Next`. On omega-ubuntu the exit code was
  139, a segmentation fault; where it came is not recorded. In drhook-mcp that process is the worker: the session is lost, and
  the next launch works.
- **Silence:** `drhook_locals` on a running target answered "0 variables", with no word that the target ran.

## Why

- **Lost:** the engine looks for the file in the loaded modules, and when it does not find it, it puts the breakpoint on a list for the pump
  to bind at a module's load. A module that loads between the two is in neither: the search had passed, and its load event found nothing on
  the list.
- **Crash:** mscordbi puts every enumeration of app domains, assemblies and modules on a list that it clears at the next `Continue`
  (`GetContinueNeuterList` in `CordbProcess::EnumerateAppDomains`, `CordbAppDomain::EnumerateAssemblies` and
  `CordbAssembly::EnumerateModules`, dotnet/runtime release/10.0). The pump continues the target after each module's load, while the other
  thread walks the list.
- The engine's rule was that the two threads take turns: breakpoints change only at a stop. The comment beside the lists said so, and
  nothing held a caller to it. After a `drhook_continue` that did not wait, no tool did.

A lock over DrHook's own lists would have cured the loss, and not the crash.

## What changed

- `DebugSession` refuses an operation that reads the target or changes its breakpoints unless the target is at a stop.
- `DebugSession.WhileHalted` halts a running target, does one such operation, and lets the target run on. A step that has not completed
  goes on. A stop of the target's own that comes first is kept.
- drhook-worker uses it for `drhook_break_source`, `drhook_break_function`, `drhook_break_remove` and `drhook_break_clear`.
  `drhook_locals` and `drhook_expand` say that the target is running.
- Listing the breakpoints stays valid while the target runs, and holds a lock against the pump's change of the lists.

## Checked

`RunningTargetTest` holds the rule: the refusals, a breakpoint set while the target is halted and then hit, and the worker's tools on a
watched target that runs on. The loss itself depends on timing, so the probe measures it, not a test.

## Records

[`141-bind-while-loading/`](141-bind-while-loading/): the probe's output before and after, per machine.
