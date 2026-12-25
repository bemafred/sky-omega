# DRHOOK.md

DrHook is Sky Omega's runtime observation substrate — the debugging counterpart to Mercury's semantic memory ([MERCURY.md](MERCURY.md)). Use it when you need to understand what code is actually doing — not what you think it's doing.

The substrate is `DrHook.Engine` — a BCL + P/Invoke + source-gen COM implementation of `ICorDebug` interop, with `libdbgshim` bundled per-RID via NuGet. `netcoredbg` was retired at 1.8.2; the previous DAP-over-stdio path no longer exists.

> **Surface-redesign note (2026-05-31):** the MCP tool names below are the **post-rename** surface shipped by [ADR-010](docs/adrs/drhook/ADR-010-mcp-tool-surface-redesign.md) (Accepted) Tier 1. Names now follow established IDE-debugger convention (`launch` starts a new process, `attach` connects to a running one) and agree with the substrate's own `DebugSession.Launch` / `.Attach` vocabulary. The previous `drhook_step_*` names are shown in the "Former name" column for one transition cycle. Capabilities are unchanged from before the rename.
>
> **Production-suitability status:** [ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md) (Accepted, Step 7 under way) governs how a session ends and how DrHook stays usable when its debugger does not. Each session runs in a debugger worker of its own (6.7), which drhook-mcp watches and discards when it fails (6.8), with a journal of what it ended (6.9). An ordinary end detaches first, then asks the target to exit with SIGTERM, on Windows CTRL+BREAK, and never kills it (6.2, 6.4). `drhook_kill` stops the target before it kills it (6.3). These replace [ADR-008](docs/adrs/drhook/ADR-008-process-lifecycle-discipline.md)'s Decisions 1 and 3; its other decisions, and [ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) Phases 1, 2 and 8, stand. The whole solution's tests run on every push on six GitHub runners: macOS arm64 and x64, Linux x64 and arm64, Windows x64 and arm64 (`.github/workflows/test.yml`). Probes run on the same runners through `.github/workflows/drhook-probe.yml`, and on our machines: omega (macOS arm64), omega-ubuntu (Linux arm64), omega-windows (Windows arm64) and elite (Linux x64). The first runs on each platform are findings [92](poc/drhook-engine/findings/92-linux-first-run.md) (Linux x64), [96](poc/drhook-engine/findings/96-windows-arm64-first-run.md) and [97](poc/drhook-engine/findings/97-windows-launch-stdio-isolation.md) (Windows arm64), and [98](poc/drhook-engine/findings/98-dbgshim-unload-tls-destructor-segv.md) and [99](poc/drhook-engine/findings/99-attach-before-debugger-started-segv.md) (Linux arm64). Not yet: ADR-016's production gates; the older probe corpus, 02 to 56, on every platform (ADR-007 Phase 9); and musl, where a launch is refused until its libc types are measured.

## When to Use DrHook

**Use DrHook when:**
- A bug persists after your first fix attempt — you're guessing, not observing.
- The behavior depends on runtime state (buffer positions, loop iterations, async continuations).
- You need to verify an assumption about control flow or data at a specific point.
- Increasing a constant or adding a workaround feels like the right fix — it never is.
- You're about to change code you haven't observed running.

**The rule:** If you've made two attempts at fixing something and it's still broken, stop coding and start observing. DrHook exists for exactly this moment.

## Methodology: Observe Before Fixing

1. **Reproduce with minimal input.** Create the smallest possible test case that triggers the bug. Use file-based apps (`.cs` scripts) for quick iteration.
2. **Set breakpoints at the decision points.** Not at the error — at the code paths that lead to the error. The bug is in the decision, not the exception.
3. **Step through and record state.** Use `drhook_locals` at each stop to capture actual values. Compare what you see with what you expected.
4. **Identify the invariant violation.** The bug is where reality diverges from your mental model. Once you see the actual state, the fix is usually obvious.
5. **Fix and verify.** Change the code, re-run with the same breakpoints to confirm the fix.

## DrHook MCP Tools

26 tools. Every state-changing operation and every inspection that reads target state takes a `hypothesis` parameter — state what you expect *before* you observe (Sky Omega epistemic discipline; ADR-010 Decision principle 5).

The session's tools run in a debugger worker of the session's own, `drhook-worker`, which drhook-mcp starts at `drhook_launch` or `drhook_attach` and asks to exit when the session ends (ADR-016 6.7). drhook-mcp keeps the observation tools, the drains (every record a worker's session gets is forwarded to drhook-mcp's buffers as it happens) and the workers that hold a target `drhook_stop` left running, so `drhook_kill` can still end it. The results are the session's own, as before. drhook-mcp itself loads no debugger. The worker runs from `worker/` beside drhook-mcp, so a change to DrHook reaches it as it reaches drhook-mcp: disconnect, rebuild, reconnect.

**A worker that stops answering, or loses its debugger, is discarded** (ADR-016 6.8). While a tool runs, drhook-mcp asks the worker every 5 s how it is. A health request unanswered for 5 s, or debugger work (not a wait for the target) running past 30 s, marks the worker suspected. drhook-mcp then kills the worker, ends an owned target that still runs under the same identity, and leaves a borrowed one as it is. The tool answers `status: workerDiscarded`, with the reason, the cause (`DebuggerError`, `ExitNotDelivered` or unknown), and the target's state as the OS shows it and as it was last reported. The anomalies `WorkerSuspected`, `WorkerDiscarded` and, for a borrowed target held at a stop on Unix, `TargetLeftHeld` say what happened. A worker whose debugger is lost (`stoppedReason: debuggerLost`) is discarded after it has answered. The session is over either way; the next `drhook_launch` or `drhook_attach` starts a fresh worker. A borrowed target that was held at a stop stays frozen on Linux and macOS (finding 106).

**The journal** (ADR-016 6.9): `journal.ndjson` in DrHook's directory (`~/Library/SkyOmega/drhook` on macOS, `~/.local/share/sky-omega/drhook` elsewhere, beside the rendezvous socket). drhook-mcp appends one line, flushed to disk, before every discard, every kill of an owned target after a discard, and every `drhook_kill`. Each line records identities (PIDs, start times, the program's path), the reason and cause, and the target's last reported state; never arguments, environment or values. It is bounded at 4 MB, then `journal.ndjson.1`. Each `WorkerDiscarded` anomaly carries its entry; consolidate them into Mercury.

### Session lifecycle

| Tool | What it does | Former name |
|------|---------------|-------------|
| `drhook_launch` | **Launches a NEW process** under debugger control (Owned session). A launch whose runtime never answers the debugger, a rare fault of the runtime, is made once more by itself, and the reply says so in `launchedAgain`. | `drhook_step_run` |
| `drhook_attach` | **Attaches to an already-running .NET process** by PID (Borrowed session — target survives the session). With `sourceFile` and `line` it runs to a breakpoint; without them it halts the program at once, which is the way into one that hangs. | `drhook_step_launch` |
| `drhook_stop` | **Ends the session** — the normal finish. Borrowed: detaches, target keeps running. Owned: detaches first, then asks the target to exit with SIGTERM, on Windows CTRL+BREAK (finding 110, ADR-016 6.2, 6.4). The result's `targetExit` says how it ended: a program with a handler exits 0, one without is killed by signal 15 (on Windows it exits with `0xC000013A`). A target still running ~2 s later is **left running, not killed**: the result says `targetLeftRunning` with its `pid`, and `drhook_kill` ends it. | `drhook_step_stop` → `drhook_detach` |
| `drhook_detach` | Detaches and **leaves the target running** (deliberate). Borrowed: the target keeps running un-debugged. Owned: the launched target is detached cleanly (breakpoints deactivated first so it does not hang) and reparents to the system's first process (launchd on macOS, systemd or init on Linux) when DrHook ends (PPID=1) — F-010-2, closed. `status: detachRefused`, from here or `drhook_stop`, means the debugger could not let go: the target can be left halted, and its `pid` is given so you can end it through the operating system. | *(new — ADR-011 D1)* |
| `drhook_kill` | **Forcibly terminates** the target — anomaly escape hatch, *not* normal cleanup; every call is worth investigating. Owned and borrowed alike (`DebugSession.Abandon`, ADR-016 6.3): the target is stopped first (a running one is paused, ~2 s bound) and killed through the OS while stopped, so no debugger request is in flight when it dies; `killedWhile` says `stopped`, or `running` when it did not stop in time, which can leave the debugger hung. `targetExit` is the OS record; when mscordbi collected that record first, it is the SIGKILL DrHook sent, marked `sentByDrHook`. Borrowed: a deliberate force on a program that is not DrHook's (F-010-1). With no active session it ends a target `drhook_stop` left running, after checking its pid still names that process (`pid` picks one when there are several). | *(new — ADR-011 D1)* |

`drhook_step_test` was **removed** in this rename (it only ever returned "not implemented") — see [What's NOT yet shipped](#whats-not-yet-shipped).

### Execution control

| Tool | What it does | Former name |
|------|---------------|-------------|
| `drhook_continue` | Resume execution; optionally wait for next stop | `drhook_step_continue` |
| `drhook_pause` | Halt the running process (`ICorDebugController.Stop`): every thread stops, and the stop names none, so it has no location, stack or locals and cannot be stepped | `drhook_step_pause` |
| `drhook_step_over` | Step over (execute the current line without descending into calls, to the next statement with a source line) | `drhook_step_next` |
| `drhook_step_into` | Step into the method call on the current line, stopping only in code with a PDB (Just My Code) | *(unchanged)* |
| `drhook_step_out` | Step out of the current method, back to the caller | *(unchanged)* |

### Breakpoints

| Tool | What it does | Former name |
|------|---------------|-------------|
| `drhook_break_source` | Set source breakpoint at file:line. Optional policy: `condition` (C# expression evaluated each hit — typed via Roslyn → System.Linq.Expressions → `LambdaExpression.Compile()` so int/double/bool operands keep their CLR types), `hitCount` (the Nth hit at which the condition holds; `hitMode` for `at-least` or `every` Nth), `logMessage` (template like `"counter={counter} times2={counter*2}"` — `{expr}` fragments compile the same way, including typed arithmetic, and render via `Convert.ToString(InvariantCulture)`), `suspend` (`"all"` to stop, `"none"` for a non-stopping logpoint that auto-resumes after each emit). | `drhook_step_breakpoint` |
| `drhook_break_function` | Set function breakpoint by method name. Same optional policy parameters as `drhook_break_source`; both `condition` and `logMessage` see method arguments + locals at entry. | `drhook_step_break_function` |
| `drhook_break_exception` | Set exception breakpoint by `typeName` (full CLR name, or `"*"` wildcard). Optional `phase` (`"any"`/`"first-chance"`/`"user-first-chance"`/`"catch-handler-found"`/`"unhandled"`), `condition`, `hitCount`, `logMessage`, `suspend`. SUBCLASS-AWARE — a filter on a base type matches every subclass, including types defined in the target's own module (verified for target-defined hierarchies by probe 57). Multiple filters compose with OR. Without one, only an unhandled exception stops the session; arm `"*"` with `"first-chance"` to stop at every throw. | `drhook_step_break_exception` |
| `drhook_break_list` | List all breakpoints (source + function + exception) with full descriptors per entry — `id`, location, `hits` running count, and `policy` (when attached — `condition`/`hitCount`/`logMessage`/`suspend` as the agent supplied). | `drhook_step_breakpoint_list` |
| `drhook_break_remove` | Remove a breakpoint or exception filter by its substrate-assigned `id`. Use `drhook_break_list` to discover ids; dispatches to the right substrate path automatically. | `drhook_step_breakpoint_remove` |
| `drhook_break_clear` | Clear all breakpoints, or by category (`source` / `function` / `exception`) | `drhook_step_breakpoint_clear` |

### Inspection

| Tool | What it does | Former name |
|------|---------------|-------------|
| `drhook_threads` | **Every thread at the current stop**, a Pause stop too: its id, name and stack with lines, and the lock it waits for with the thread that holds it. Threads that wait for each other are told as a `DEADLOCK`. `waitsFor.variables` names what holds the awaited object; `certain: false` means that the runtime told only the holder, and any of them can be it (a `lock` on an object on .NET 11) | — |
| `drhook_locals` | Inspect locals + arguments at current stop. `depth` 1 (the default) gives each object and array one level of children, 0 none; `drhook_expand` goes deeper, one level a call, into arrays of any rank (`[1,2]`). By default the stop's own thread and its newest frame; `thread` and `frame` choose others, as `drhook_threads` shows them ([ADR-018](docs/adrs/drhook/ADR-018-debugging-a-multi-threaded-target.md)) | `drhook_step_vars` |
| `drhook_snapshot_image` | Render the CURRENT debug-state as a PNG **image** you can see — the same compact view `drhook-viz-console` shows (session, stop, call stack, source-on-step pane, locals/args, breakpoints), rasterized through the SHARED renderer so the image is exactly what a view shows. Returns a caption + the image. Requires a `hypothesis`. (ADR-012 visual snapshot.) | *(new)* |
| `drhook_expand` | Lazily expand **one level** of an object or array at the current stop — the navigable replacement for deep `drhook_locals`. Name the variable as `drhook_locals` shows it (local, `this`, or parameter name) plus an optional `/`-separated child path (field names, `[i]` for array elements). Returns the node's immediate children, each flagged `hasChildren`. Bounded per call, so arbitrarily large graphs stay observable. | *(new)* |
| `drhook_capture_visual` | Capture a **GUI debuggee's own rendered window** as a PNG — cooperation-free, by func-evaluating the target's framework render APIs at the current stop (nothing added to the target). Precondition: stopped **on the UI thread** (break at a timer tick / event handler, continue to it). For Avalonia; WPF and WinUI are not built yet. **Characterized limit:** in 1 of 41 observed captures the app's UI thread was left hung after detach (macOS beachball); root cause unreproduced — see the pitfall below. (ADR-012 Q8 (a).) | *(new)* |

### Observation (no session required)

| Tool | What it does | Former name |
|------|---------------|-------------|
| `drhook_processes` | List .NET processes (EventPipe-driven enumeration) | *(unchanged)* |
| `drhook_snapshot` | Thread/stack snapshot of a running process (EventPipe); it does not hold the process, and its sampler pauses the threads for a moment at each sample. A runtime that does not answer in 10 s is told as `status: notAnswering`: a process that a debugger holds at a stop is one, so continue it first. Requires `hypothesis` parameter. | *(bounded 2026-12-23)* |

### Substrate diagnostics

| Tool | What it does | Former name |
|------|---------------|-------------|
| `drhook_drain_anomalies` | Drain the engine's structured-anomaly buffer (substrate-correctness signals the engine detected but didn't raise as exceptions — late mscordbi callbacks, depth-clamped inspections, unexpected HRESULTs, worker-thread exceptions). Substrate-grade observation that no IDE debugger exposes. | *(unchanged)* |
| `drhook_drain_console` | Drain a LAUNCHED debuggee's captured stdout/stderr (isolated to a DrHook pipe per D2) — chunks tagged Stdout/Stderr, newest-last, with a dropped count. Pull while stepping a console app to see what it printed. | *(new — ADR-011 D3)* |
| `drhook_drain_log` | Drain logpoint output — rendered `logMessage` templates from `suspend='none'` breakpoints (+ faults, `isFault`: a condition that could not be evaluated, a message that could not be rendered). Closes the gap where logpoint output was dropped at the MCP layer. | *(new — ADR-011 D3)* |

**Every step, continue, pause and locals response carries the target's process metrics**: its working set, private bytes and thread count, each with its change since the previous response (`deltaWorkingSetMB`, `deltaPrivateBytesMB`, `deltaThreadCount`). No extra tool call is needed. .NET's `Process` reads them, from a stopped target as from a running one. Private bytes are `VmData` on Linux and the committed private bytes on Windows; on macOS .NET gives none, and the field is left out. `drhook_snapshot` counts GC events and lock contention over its capture. From the switch to DrHook.Engine at 1.8.1 until 2026-12-15 the `metrics` field was a placeholder.

**`metrics.gc` tells what the target's garbage collections did since the previous reply** ([ADR-019](docs/adrs/drhook/ADR-019-a-monitor-beside-every-debug-session.md)). The launch, attach, step, continue, pause and locals replies carry it, and so does the reply that tells of the target's end:

```json
"gc": { "gen0": 30, "gen1": 6, "gen2": 3, "pauseMs": 772.6, "longestPauseMs": 359.2, "heapMB": 116.4,
        "waitedOnDebugger": { "collections": 30, "restarts": 9320 } }
```

- `gen0` counts every collection, `gen1` those of generation 1 or above, `gen2` those of generation 2, as `GC.CollectionCount` does. None is reported as zeros.
- `pauseMs` is how long collections held the target's threads, and `longestPauseMs` the longest of them. `heapMB` is the heap's size after the last collection that has ended.
- `backgroundRunning` is there, and true, while a collection of generation 2 runs in the background. It is counted from its start; the stop holds its thread too, so its heap size comes in a later reply.
- `waitedOnDebugger` is **the debugger's effect, not the target's**: suspensions the runtime had to begin again because the debugger had a thread at an unsafe place, and how often. It is there only when there were some. A pause that has it says nothing of the target without a debugger.
- `incomplete` is there when events are missing: the target wrote them faster than they could be sent, or its last ones never came, as when it is killed. There were then at least as many collections as the numbers say ([finding 156](poc/drhook-engine/findings/156-lost-gc-events.md)).
- `notMeasured`, with the reason, stands in place of the numbers when the monitor does not run. The launch and attach replies say so in `monitor`. A target started with `DOTNET_EnableDiagnostics_IPC=0` cannot be watched; it is debugged as before.

The numbers come from a session of the runtime's GC events, which DrHook opens before the target's first collection under the debugger. The runtime sends its events in batches, so a reply at a stop waits until 300 ms have gone by since the stop: a collection just before a stop is in that stop's reply ([finding 133](poc/drhook-engine/findings/133-monitor-latency.md)). The session changes the target's timing a little, about a millisecond a collection without a debugger ([finding 130](poc/drhook-engine/findings/130-eventpipe-session.md)).

## Debug-State Visualization (ADR-012 Phase 2)

The MCP tools above are how the **agent** drives DrHook. A parallel surface lets a **human watch the same session live**: the engine publishes a unified debug-state to a rendezvous socket, and standalone views render it. This is [ADR-012](docs/adrs/drhook/ADR-012-debug-state-surfaces.md) (Phases 1–2 built and dogfooded end-to-end, 2026-06-26).

**Ownership.** The debug session is **owned by the LLM** (the MCP server). Views are **standalone, human-launched** processes that *connect in* — at Phase 2 they are read-only and never spawn or drive the session. Terminating a view never affects the ongoing session; ending the session cleanly drops the views.

### The rendezvous socket

While a session is active, the engine binds a fixed, well-known Unix-domain socket and publishes to it:

- **macOS:** `~/Library/SkyOmega/drhook/session.sock`
- **Other POSIX:** `~/.local/share/sky-omega/drhook/session.sock` (Windows AF_UNIX is a later refinement)

One active session at a time, so a fixed path is the whole rendezvous — no broker, no registry. The socket is created on `drhook_launch` / `drhook_attach` and unlinked on session end (a stale socket is unlinked on bind). A connecting view receives the session's **delta history** (what the session emitted before the view connected: hypotheses, console output, log and anomaly records, events; the most recent 1,000), then a **snapshot** of the current state, then the live **delta stream**, as **NDJSON** — one JSON message per line (`{"type":"snapshot"|"delta", …}`). The sequence numbers on one connection only rise. Before the first stop there is no snapshot yet, and the history is sent alone. The other views wait while one view is sent the history, so a view that does not take it within the send timeout (2 s) is dropped.

### The console view: `drhook-viz-console`

```bash
# while a DrHook session is active (the agent has launched/attached a target):
drhook-viz-console                # installed by tools/install-tools.sh; optional: a socket path as the one argument
drhook-viz-console --follow       # wait for a session, and for the next one after it ends, until Ctrl+C
dotnet run --project src/DrHook.Viz.Console          # the same, from source
```

It prints what the session emitted before it connected, one line per delta, then the snapshot-on-connect — session (pid, owned/borrowed, runtime, exec state), execution position (stop reason, top frame, call stack), locals + arguments, breakpoints, and the console/log/anomaly stream counts — then one line per delta as the agent steps, and a clean `disconnected` when the session ends. Without `--follow` it then exits, and it exits at once when no session is up; with `--follow` (`-f`) it waits and tails the next session too. It is also **the first proper DrHook debuggee** — a clean .NET app to `drhook_launch` and step.

### The dashboard: `drhook-viz-tui`

```bash
# in a real terminal (it refuses to run with redirected I/O), before or during a DrHook session:
drhook-viz-tui                    # installed by tools/install-tools.sh; optional: a socket path as the one argument
dotnet run --project src/DrHook.Viz.Tui              # the same, from source
```

A full-screen view that **redraws in place** (the console view *appends*): a title bar (pid, owned/borrowed, runtime, execution state, stop reason, snapshot #, connection status) over fixed panes — **stack** | **source-on-step** (caret on the stopped line), **locals/args** | **breakpoints** (with hit counts), **braid / events** (the agent's hypotheses interleaved with lifecycle events and logpoint output), **console** (the launched target's stdout/stderr) | **anomalies**. BCL `System.Console` + ANSI only (ADR-012 Q2): alternate screen, changed-rows-only redraw, at most one frame per 50 ms however busy the stream. Debuggee text is sanitized — a target printing ANSI escapes cannot take over the screen. It can be started before any session and left running: it shows `waiting for a session (q to quit)` until one starts, connects to it, and on session end keeps the last picture with `session ended, waiting for the next (q to quit)` until the next session replaces it (it looks for the socket twice a second). A dashboard that connects after the session started is sent what the session emitted until then, so the braid opens with the hypothesis the session was launched with and the console pane has the target's output from its first line (since 1.8.42; the server keeps the session's most recent 1,000 deltas for this). Since 1.8.43 the title gives the target's state as it is now: `Stopped: Breakpoint` at a stop, `Running` once a resumed target has run for 250 ms without stopping again (a step that completes sooner does not blank the panes), and at the end how the target ended, `target exited with code 3` or `target was killed by signal 11 (SIGSEGV)`. When a session is ended at a stop (`drhook_stop`, `drhook_detach`, `drhook_kill`) the panes keep that stop and the title reads `last: Stopped: Breakpoint`; the reason given to the tool is the braid's last line. Two panes show less than the stream holds, so that what you look for stays on screen: the braid pane puts the lifecycle events between two hypotheses on one line, each name once with its count (`LoadAssembly ×8  LoadModule ×8  NameChange  CreateThread`), and the console pane shows the target's output as lines, each led by its stream, not as the chunks the pipe delivered, and without the terminal escape sequences a target uses to colour its output. On a narrow terminal (a phone over ssh, about 75 columns) a stack frame that does not fit keeps its method and line and loses its namespace, then its type, then its file name (`RenderDelta:83`); a hypothesis wraps onto the next rows; a breakpoint's hit count comes before its location. `drhook-viz-console` prints every delta in order, a console delta as one line per line of output. **q** or Ctrl+C quits and restores the terminal. Read-only, like every view: closing it never affects the session. It does **not** host the target's terminal (ADR-012 Q5 — no PTY; interactive stdin is a separate, deferred increment). Needs at least 60×16; 110×34 or larger shows every pane comfortably.

### Architecture — one client, many views

Layered like Mercury's `Mercury.Abstractions ← Mercury.Sparql.Tool ← Mercury.Cli.Sparql`, so console / TUI / GUI share one client + model:

| Layer | Project | Scope |
|-------|---------|-------|
| Protocol contract | `DrHook.Wire` | The NDJSON wire DTOs + source-gen `WireCodec` + `WireRendezvous`. Zero-dependency; both the server and every view depend on it. |
| Client library | `DrHook.Viz` | `DebugStateClient` (connect, read, parse, update model, push to a view), `DebugStateClientModel` (snapshot + bounded delta tail), `IDebugStateView` (the seam views implement). BCL-only; references **only** `DrHook.Wire`. |
| View | `DrHook.Viz.Console` | The console renderer (`ConsoleDebugStateView` over a `TextWriter`). The planned TUI (Phase 4) and Avalonia GUI (Phase 6) are richer renderings of the **same** client + model. |

**Server side:** `DrHook.Engine/Transport/DebugStateServer` publishes the snapshots and the delta stream, and keeps the session's most recent deltas to replay to a view that connects (emptied at session end); `EngineSteppingSession` wires it as a `CompositeEventSink` member, in the session's debugger worker (ADR-016 6.7): the publisher runs where the session runs. A snapshot is published after each stop, when a resumed target has run for 250 ms without stopping again (`Running`; at once for `drhook_continue` with `waitForBreakpoint=false`), and when the target exits or the debugger is lost (the session's last picture; an exit carries how the target ended, `session.exit` on the wire). At session end the server sends the views what was published before it stops, for at most the send timeout, and then closes them. The server **never calls into `DebugSession`** — the request-thread *driver* captures the immutable snapshot and pushes it, so there is no transport↔stepping concurrency hazard; the running snapshot reads no target state. Best-effort throughout: a transport fault never breaks a debug response.

**Shipped since Phase 2:** the full-screen TUI dashboard `drhook-viz-tui` (Phase 4, 2026-10-03), source-on-step + typed value rendering, the `(hypothesis, observation)` braid as a delta kind rendered inline (Phase 3), and `DrHook.Capture` persisting the braid to a Mercury store. **Not yet:** command-in / control (Phase 5), the Avalonia GUI sibling (Phase 6), hosting the target's PTY (interactive stdin — deferred, ADR-012 Q5).

## What's NOT yet shipped

Substrate work is required before these surfaces become functional:

- **Watch expressions.** Substrate has narrow func-eval for parameterless and single-int-arg static methods (`DebugSession.TryEvalStaticCall`, `TryEvalStaticCallInt`). General agent-driven Roslyn-based expression evaluation against locals/arguments/`this` outside breakpoint policies is not surfaced as its own MCP tool. ADR-010 Tier 3 (`drhook_watch`, finding F-010-3 — small, since Increment 7 shipped the typed `CSharpCondition` translator).
- **Call stack frame switching.** `GetStackFrames` returns frames as formatted strings; locals are read from the top frame only. Frame-selection state and rich frame records are ADR-010 Tier 2 (`drhook_frames`, verify) / Tier 3 (substrate).
- **Set next statement.** ICorDebug `SetIP` is not exposed at the substrate level. ADR-010 Tier 3.
- **Data breakpoints.** Not in the substrate today; ICorDebug support level is an Open Question per ADR-010 §Open. ADR-010 Tier 3.
- **Run to cursor.** Composable from existing primitives (`SetBreakpointAtLine` + `Resume` + remove-on-hit); not yet packaged as a tool. ADR-010 Tier 2.
- **Test-project launch.** `drhook_step_test` was removed in ADR-010 Tier 1 (it only returned "not implemented"). Replacement: ADR-010 Tier 3 lets `drhook_launch` accept a `.csproj` target and dispatches MTP / VSTest internally. Until then, attach to the testhost child with `drhook_attach`. Its first stop can be the host's own `Debugger.Break()` (`stoppedReason: debuggerBreak`): `drhook_continue` goes on to your breakpoint.
- **Multi-session.** One debug session at a time per MCP server: drhook-mcp's supervisor runs each in a worker of its own (ADR-016 6.7), one session at a time. Substrate's `DebugSession` is per-session; one session at a time is the MCP-layer constraint. ADR-010 §Open Question 9.
- **Cross-platform, in part.** Every push is tested on six runners, and the probes run on the runners and on four machines of ours (see the status note at the top). The older probe corpus, 02 to 56, has not been run on every platform (ADR-007 Phase 9), and a launch on musl is refused.

## Workflow Example: Parser Buffer Bug

```
# 1. Write minimal repro as file-based app
tools/repro-parser-bug.cs

# 2. Build it to a DLL (do NOT use `dotnet run --file` — see Launch Requirements)
dotnet build tools/repro-parser-bug.cs

# 3a. Launch a NEW process under debugger control (Owned session):
drhook_launch: program=dotnet, args=["exec", "tools/bin/Debug/net10.0/repro.dll"],
               sourceFile="...", line=..., hypothesis="..."

# 3b. OR attach to an already-running process (Borrowed session):
drhook_processes              # find pid
drhook_attach: pid=<pid>, sourceFile="...", line=..., hypothesis="..."

# 4. Add more breakpoints at decision points (with optional policy)
drhook_break_source: sourceFile="src/Mercury/Turtle/Buffer.cs", line=17   # Peek
drhook_break_source: sourceFile="src/Mercury/Turtle/Buffer.cs", line=240, # FillBufferSync, only when buffer is near empty
                     condition="_bufferLength - _bufferPosition < 8"
drhook_break_source: sourceFile="src/Mercury/Turtle/Buffer.cs", line=240, # FillBufferSync, sample every 5th hit
                     hitCount=5, hitMode="every"

# 5. Run to breakpoint; inspect state
drhook_continue
drhook_locals                 # locals + arguments at the stop

# 6. Step through the refill logic
drhook_step_over              # execute current line without descending
drhook_locals                 # verify positions after shift
drhook_step_into              # follow into a method call
drhook_step_out               # return to caller

# 7. End session
drhook_stop                   # normal end — Owned: target gracefully terminated; Borrowed: target survives
```

## Launch Requirements

**Pre-build targets before launching.** `dotnet run --file` compiles before executing — when used with `drhook_launch`, the compilation step delays the attach window and the launched-suspended state expected by `RegisterForRuntimeStartup`.

```bash
# Build first
dotnet build path/to/Project.csproj -c Debug

# Then launch:
drhook_launch: program=dotnet, args=["exec", "path/to/bin/Debug/net10.0/Project.dll"], ...
```

## Debugging targets: compiled apps and single-file harnesses

Both target kinds must be **Debug-compiled** — a Release build optimizes away locals and sequence points. Launch mechanics are in [Launch Requirements](#launch-requirements) above; this section covers the two kinds and the friction each brings.

### The two kinds

- **Stand-alone compiled target** — a built `.dll`. Pre-build (`dotnet build … -c Debug`), then `drhook_launch` (own the process) or `drhook_attach` (borrow a running one).
- **Single-file app / tool / harness** — a `.cs` file-based app (`#:project …`) that `dotnet run` builds (a *file-based* app — distinct from a `PublishSingleFile` *deployment*, covered in [Single-file deployments](#single-file-deployments-publishsinglefile) below). The probe corpus is this kind; a harness usually **spawns its target and attaches** (`poc/drhook-inspection-robustness/adr014-*`). Debug-compiled by default.

### Manage the file-based-app cache when iterating

File-based apps cache their compiled output, and a cached build can be older than your source. DrHook takes a `.pdb` only when it belongs to the module's own build: `dotnet run x.cs` after an edit leaves the last build's `.pdb` beside the new program, and the right one is found where the compiler wrote it ([finding 151](poc/drhook-engine/findings/151-symbols-of-another-build.md)). When only another build's is found, the reply about the breakpoint says so. A source edited since the last build is not told: build again. Defenses:

```bash
# iterate with --no-cache so the build matches your source:
dotnet run --no-cache --file harness.cs -- <args>
```

If a harness **spawns** a target file-based app, spawn THAT with `--no-cache` too — otherwise the debugged target is stale even when the harness is fresh:

```csharp
new ProcessStartInfo("dotnet", $"run --no-cache --file \"{targetPath}\"")
```

### Breakpoints and module resolution

- **Prefer function breakpoints for iterative work.** `drhook_break_function` / `DebugSession.SetBreakpoint(module, type, method)` resolve via **metadata tokens** — immune to stale PDB line-maps and unambiguous on multi-method files. `drhook_break_source` / `SetBreakpointAtLine` depend on the PDB line table, which an old build of the source breaks. When a line breakpoint won't bind, switch to a function breakpoint and rebuild `--no-cache`.
- **Type names are namespace-qualified** (`SkyOmega.Mercury.Sparql.Types.BindingTable`, not `BindingTable`), and **private methods resolve fine** — metadata ignores accessibility, so you can break in `EnsureStringCapacity`.
- **The module hint is a substring, resolved most-specific-first** — `"Mercury"` resolves to `SkyOmega.Mercury.dll`, not `.Abstractions`/`.Runtime` (ADR-014 taught `FindModule` to prefer an exact assembly-name / trailing-namespace-segment match over the old first-substring-wins). A unique substring still resolves to its one match.

### Single-file *deployments* (`PublishSingleFile`)

Distinct from the file-based "single-file app / harness" above: a **`PublishSingleFile=true`** deployment bundles the managed assemblies into one native apphost. DrHook debugs these — **launch the apphost directly**, not via `dotnet exec`:

```bash
dotnet publish App.csproj -c Debug -r osx-arm64 --self-contained false -p:PublishSingleFile=true
drhook_launch: program=path/to/publish/App, args=[], sourceFile=…, line=…   # the apphost itself, no "dotnet exec"
```

It works because the app still runs on CoreCLR, so ICorDebug attaches. The wrinkle is symbols: the app assembly loads **from the bundle**, so ICorDebug reports it by a bare name with **no on-disk PE**. DrHook recovers the symbols automatically, keyed on `DebugType`:

- **`DebugType=portable`** (the default) — DrHook reads the sidecar `App.pdb` next to the apphost.
- **`DebugType=embedded`** — the PDB is inside the bundle; DrHook reads the loaded module's PE image from target memory and extracts the embedded PDB.

Either way you get source breakpoints, **local names** (from the PDB) and **argument names** (resolved from the loaded module's metadata, since the `Param` table is in the bundle, not the PDB). Still **Debug-compiled** — a Release single-file optimizes away locals and sequence points. See [finding 85](poc/drhook-engine/findings/85-single-file-breakpoints.md) and the `single-file{,-embedded}-smoke.cs` probes.

**NativeAOT is _not_ debuggable.** It compiles to native machine code with **no managed runtime**, so ICorDebug doesn't apply — use native tooling (lldb / the `.dSYM`). Watch out: **`dotnet publish app.cs` on a file-based app defaults to NativeAOT** — pass `-p:PublishAot=false -p:PublishSingleFile=true` to get a debuggable *managed* single file.

### Check the flags first

Before scripting around a tool, read its flags — `--help`, or `/?` on Windows. The MTP runner's real `--filter` / `--list-tests` / `--output` flags were found this way; guessing them wastes a cycle.

## Lifecycle discipline & common pitfalls (for AI operators)

> **Why this section exists.** DrHook is the first interactive debugger built for an LLM operator — there is no training corpus on *driving* a debugger, so the mistakes below are easy to make and **will recur every session unless they are written down**. This section is the training surface. Read it before a debugging session; these are real mistakes made while building the tool, not hypotheticals.

- **No `Debugger.Break()` crutch.** `drhook_launch` takes a `sourceFile`+`line` and arms that breakpoint *before main runs* — the engine holds the target at the entry module's load (ADR-011 Layer-2 hold-gate, derived from the launched module) and binds it there. A `dotnet exec X.dll` launch stops **directly at your breakpoint with no `Debugger.Break()` in the target**. On Windows this holds since 2026-11-16: until then the runtime could start `Main` before DrHook had attached, so a breakpoint in the first moments of the program could be missed (finding 111). Inserting `Debugger.Break()` is an unnecessary crutch that also litters the source — rely on the launch's initial breakpoint. (A probe *smoke* that calls `DebugSession.Launch` directly gets the same hold-gate by passing `entryModule:`; only without it does it need a self-stop.)

- **Only an unhandled exception stops a session, unless you ask for more.** With no exception breakpoint armed, a caught exception, the target's own or the runtime's, does not stop the session, at any phase; an unhandled one stops it at `Exception(Unhandled)`, before the process dies. `drhook_break_exception` asks for the others: `typeName="*"`, `phase="first-chance"` stops at every throw, a failing test's assertion included. `drhook_break_clear` removes those too, and the session is back to the default. Until 2026-11-30 every exception stopped the session at every phase, so a failing test run took 9 continues or more to reach its end ([finding 121](poc/drhook-engine/findings/121-test-run-end.md); Martin's decision).

- **End sessions cleanly — `drhook_stop`, not `drhook_kill`.** A well-behaved target ends by running to completion (`drhook_continue` past the last breakpoint → `processExited`) or via `drhook_stop` (an exit request after the detach). For a launched target, `drhook_stop` detaches the debugger first and only then asks the target to exit, so the target is not under the debugger when it dies; until 2026-11-16 it was, and on a loaded Mac that could leave the DrHook process unable to attach or launch again (finding 110, the cause of finding 100's cascade in the tests). A target that does not exit on that request is **left running**, never killed as cleanup (ADR-016 6.2): read `targetLeftRunning`, then decide — let it finish, or end it with `drhook_kill`. On Windows the request is CTRL+BREAK to the target's own process group, so it also reaches the processes the target started and did not give a group of their own; SIGTERM on Unix reaches the target alone (ADR-016 6.4, finding 117). **`drhook_kill` is the anomaly escape hatch** — every kill is worth investigating, because it means the target was *stuck*. Do not reach for `drhook_kill` to reset a demo or switch targets; `drhook_stop` does that cleanly. `drhook_kill` stops the target before it kills it (ADR-016 6.3); a target that does not stop within ~2 s is killed while running and attached (`killedWhile: running`), which keeps the risk `drhook_stop` no longer has. A target left running is not ended when `drhook-mcp` exits; that rule is still open (ADR-016 6.2). Only one session is active at a time (`drhook_launch`/`drhook_attach` refuse with "a stepping session is already active — use drhook_stop first").

- **Which end fits which session.** End a session the way its program ends (ADR-016's scenarios):
  - *A probe, a POC, a file-based app you launched* runs to completion: `drhook_continue` until `processExited`, or `drhook_detach` and let it finish.
  - *A failing test* ends when the run reports: `drhook_break_clear`, then `drhook_continue` until `processExited` ([finding 121](poc/drhook-engine/findings/121-test-run-end.md)).
  - *A running program you attached to* goes on after the session: `drhook_detach`, or `drhook_stop`, which only detaches a borrowed target. Never kill it to end a session.
  - *A hang* does not end: `drhook_attach` without a breakpoint halts it at once, and `drhook_threads` shows each thread, the lock it waits for and who holds it, and says when they wait for each other. `drhook_locals` with a `thread` and a `frame` reads the variables there. Then `drhook_detach`. `drhook_snapshot` shows where the threads are without stopping the program. `drhook_kill` only as a deliberate act, and say why.
  - *A crash you want to catch*: launch and arm `drhook_break_exception`; an unhandled exception stops the session before the process dies (a native fault and `abort()` give no stop, [finding 104](poc/drhook-engine/findings/104-crash-boundary.md)); then continue to `processExited`.
  - *An intermittent failure* (ADR-015): each run ends on its own; continue each to `processExited`.
  - *A program with a window* ends when its user closes it: `drhook_detach`; after a `drhook_capture_visual`, read `uiLiveness`.
  - *A server or a service* (the Generic Host, ASP.NET Core) ends on a stop request. Launched: `drhook_stop`, whose SIGTERM, on Windows CTRL+BREAK, the host turns into `StopApplication` ([finding 122](poc/drhook-engine/findings/122-owned-end.md)). Attached: `drhook_detach`.

- **`debuggerLost` ends the session — nothing more can be done with it.** It has three causes. Either mscordbi reports `DebuggerError` (debugging services for the process disabled), and the result carries its `errorHR`/`errorCode`. Or the target has ended, as the operating system shows it, and mscordbi delivered no `ExitProcess` within 2 s (ADR-016 6.8; a request of the debugger's waits for a reply that never comes, finding 105), and the result carries `exitNotDelivered` and the `ExitNotDelivered` anomaly; before this rule the tool waited out its budget, up to 2 minutes, and reported a timeout. Or, only while a session ends, the target did not answer the requests of a detach within 15 s, because something holds the whole process or its launch never got under way ([finding 146](poc/drhook-engine/findings/146-a-target-that-does-not-answer-the-detach.md)): `drhook_stop` and `drhook_detach` then answer `status: debuggerLost` with `cause: DetachNotAnswered`, and say what becomes of the target. In the first two cases every tool reports `stoppedReason: debuggerLost`, and further session tools refuse. Per the ICorDebug documentation DrHook then calls nothing on the debugger's objects (not `Detach`, `Terminate` or even `Release`): an owned target is ended with the OS, a borrowed one is left as it is, and the debugger's references are kept for the life of its worker. Drain `drhook_drain_anomalies` for the `DebuggerError`, `ExitNotDelivered` or `DetachNotAnswered` record. drhook-mcp then discards the worker, and the next `drhook_launch` or `drhook_attach` starts a fresh one (ADR-016 6.7, 6.8; recovery from a lost debugger was measured with probe 106's supervisor, [finding 106](poc/drhook-engine/findings/106-worker-process.md)).

- **A launch can, rarely, never reach its first stop.** About once in 1,700 launches on omega-ubuntu, and in none of 2,000 elsewhere, the target's runtime sent its debugger the sync complete while the debugger transport was still opening, and the message was lost ([finding 125](poc/drhook-engine/findings/125-teardown-order-loop.md)). The launch then sees no stop: 15 s in, `DetachBeforeAttachEvents` (no CreateProcess from mscordbi within 5 s) is raised, and the detach that follows waits in `ICorDebugController::Stop`, which mscordbi never bounds. In drhook-mcp that wait is the worker's debugger work, so the 30 s bound applies and the worker is discarded (ADR-016 6.8; not yet seen for this case). A host that drives `DebugSession` itself, a probe or the integration suite, waits for ever. Launch again.

- **Process hygiene.** A launch that fails ends its target and says what it wrote; a session that ends takes a launched target with it or says that it was left running (`targetLeftRunning`), and `drhook_kill` ends that one. What can stay is a target whose debugger was killed, or one that `drhook_detach` left on purpose. `drhook_processes` lists the .NET programs that run and answer; one that is suspended or defunct is not among them, so look for those with the shell (`ps`). A target still running a build you have since rebuilt or deleted shows `"executableDeleted": true` (finding 93).

- **One debugger process debugs ONE runtime version — and since ADR-016 6.7 each session has a debugger process of its own.** A debugger process loads the debug components (`mscordbi` + DAC) of the *first* target's runtime version, **process-globally and persisting across session end**; a later target on a *different* runtime version fails with `HRESULT 0x80131C3C` (`CORDBG_E_DEBUG_COMPONENT_MISSING`), which DrHook now refuses up front. drhook-mcp runs each session in a fresh `drhook-worker`, so a session on .NET 9 followed by one on .NET 10 works without a reconnect (probe 115, finding 115, on omega). What follows is the history, and still holds for any host that drives `DebugSession` in its own process (the integration suite, a probe). This bites because the substrate targets **net10.0** but a file-based app (`dotnet run x.cs`) under SDK 11 builds **net11.0**, outside this repository (inside it, `Directory.Build.props` builds it for net10.0, ADR-011) — so debugging a file-based app (net11) and then a net10 target (a single-file app, a net10 project) mixes versions and the second fails. **Workaround:** keep every target in a session on one runtime version (pin file-based probes with `#:property TargetFramework=net10.0`, or use a net10 project), or **reconnect the MCP when you switch target runtime version**. (Proven root cause + the `lsof`/two-version reproduction: `poc/drhook-engine/findings/86-debugger-locked-to-one-runtime-version.md`. The earlier "single-file fails via MCP" framing here was a misdiagnosis — single-file was just a net10 target debugged after net11.)

- **Never debug a target your own process started with `Process.Start` — two reapers, and the host FailFasts.** Once attached, the CoreCLR PAL inside the in-process debug components polls `wait4(pid, WNOHANG)` and **reaps the target if it is the host's child**; the BCL reaps its `Process.Start` children too. When the PAL wins, `WaitForExit` never sees the exit and the runtime later kills the host with `Error while reaping child. errno = 10`. `drhook-mcp` is safe (it launches via `posix_spawn`, untracked by the BCL); the hazard is for any host that spawns *and* debugs — test harnesses, drivers, embedders. Start such targets under a parent (`/bin/sh -c '"$0" "$@" & wait $!'`, as `TargetSpawn.Mtp` does), or use `DebugSession.Launch`. `Attach`/`AttachAndOwn` surface the condition as the **`TargetIsHostChild`** anomaly. (`poc/drhook-engine/findings/87-dual-reaper-race.md`.)

- **`drhook_capture_visual` can — rarely — leave the captured app hung.** In 1 of 41 observed captures (2026-06-29) the app's UI thread was left deadlocked after detach: alive, but beachballing, and it had to be SIGKILLed. Every individual step (getter chain, Render, Save, detach) was shown safe in isolation, the MCP path and a direct poc path both ran clean, and a 30-capture catch-loop never reproduced it — so the root cause is unread (no stuck stack was ever captured). Treat a capture as **low-risk, not zero-risk**: prefer a target you can restart, and **if the app beachballs afterwards, sample it before killing it** (`sample <pid> 3`) — the stuck stack is the only path to the root cause. **Guard (2026-10-03):** after a capture, `drhook_detach` (and a Borrowed `drhook_stop`) queue a sentinel-deleting job on the app's UI dispatcher while still stopped, then report `uiLiveness` — `alive` if the UI thread ran it within 3 s, `unresponsive` (plus a `UiThreadUnresponsive` anomaly) if not, or `not-checked` with the reason (e.g. you released it with `drhook_continue` first, so there was no stop to queue from). Detach from the stop to get a verdict. (Probe 88: idle drains in < 50 ms; managed and native hangs never do.)

- **A removed breakpoint does not stop the session again.** `drhook_break_remove` and `drhook_break_clear` remove any breakpoint, the launch's initial one included, whether it is bound or still pending (its module not yet loaded). Hits that other threads made just before the removal still reach the debugger after it. DrHook resumes them, so none of them surfaces as a stop ([finding 126](poc/drhook-engine/findings/126-removed-breakpoint.md)).
- **A source breakpoint is set, moved, pending or refused, and the reply says which.** The file is named by its path or as much of its end as you care to write (`Buffer.cs`, `src/Mercury/Turtle/Buffer.cs`), with either kind of slash. A line where no statement starts binds to the next line where one does: the reply gives it as `boundLine`, and a hit stops there. When no loaded module's PDB names the file, the breakpoint is `pending`: it binds when a module built from that file loads, which is right for a library the target has not loaded yet and never happens for a misspelled path. `drhook_break_list` lists it under `pending`; a session that ends with it unbound names it in `neverBound`, and a launch's or attach's timeout says it has not bound. A line after the last statement of a file a loaded module was built from is refused. Until 2026-12-15 each of these was reported `added` at the line asked for, and a pending breakpoint was in no list, so a launch at a misspelled path ran the target to its end and said only that it ended.
- **A function breakpoint stands at every method its name fits.** `Parse`, `Program.Parse` and `Shop.Program.Parse` are matched from the end, with all overloads, and the reply's `methods` says where it stands. A bare name is looked for in the modules with a PDB, your code; for the framework's or a library's method give its type too. A local function goes by its own name, a constructor as `Order.ctor`, a getter as `Order.get_Total`. A module that has not loaded is not looked in, and nothing is pending: stop later, or set a source breakpoint.
- **A condition or a log message knows numbers, texts and `null`.** `text == "twelve"`, `order == null` and `{name}` work, and at an exception breakpoint `ex.Message` is a member of the exception in flight. An object renders as its type's name. `hitCount` counts the hits at which the condition holds, and `hitMode` says which of them fire: the Nth alone, `at-least` the Nth, or `every` Nth. A struct, such as a `decimal` or a `DateTime`, has no value there yet, and using one is a fault that names its type.
- **`drhook_continue waitForBreakpoint=false` leaves the target running, watched.** Between your calls DrHook waits for the target's next stop on your behalf: logpoints log, and the stops DrHook resumes by itself (a hit of a removed breakpoint, a handled exception with no exception breakpoint armed) are resumed. A stop for you that comes meanwhile is held, and your next `drhook_continue`, step or `drhook_pause` reports it instead of acting. A `drhook_pause` at a stop is refused: the target is halted already. You can set, remove and clear breakpoints meanwhile: DrHook halts the target for the change and lets it run on, a few milliseconds as a rule. `drhook_locals` and `drhook_expand` read a stop, and say so when the target runs. Until 2026-12-23 the change was made while the target ran: a breakpoint set just as its module loaded could stay `pending` for good, and the debugger could crash ([finding 141](poc/drhook-engine/findings/141-breakpoints-in-a-running-target.md)). Until 2026-12-15 nobody waited: a logpoint's first hit held the target while the reply said it ran, and a pause asked while a stop was in flight halted the target at the next resume.
- **When the target has ended, the next tool says so, whichever it is.** The target can end while it runs watched, or be killed from outside while it is at a stop, and a condition's getter can end it. The next session tool then does nothing and answers `stoppedReason: processExited` with `targetExit`: the exit code, or the signal. That includes `drhook_launch` and `drhook_attach`: drain the ended session's console and logs, which a launch would empty, and ask again. Until 2026-12-23 `drhook_locals` found "0 variables", a launch was refused as already active, and `drhook_break_source` crashed the debugger worker ([finding 140](poc/drhook-engine/findings/140-tools-on-an-ended-target.md)).
- **Every stop halts every thread; a Pause stop names none.** A .NET debugger cannot stop one thread: a breakpoint, a step and a pause each halt all of the target's managed threads. A breakpoint's or a step's stop names the thread that made it; the steps act on that thread, and `drhook_locals` and `drhook_expand` do unless you name another. A `drhook_pause` stop names none, since no thread stopped the process: it has no location or stack of its own, `drhook_locals` needs a `thread` there, and a step is refused (until 2026-12-15 it ended the session's callback pump with a `NullReferenceException`, a `WorkerException` anomaly). To stop on a thread, set a breakpoint and continue to it; to see where each thread is, use `drhook_threads` at the stop, or `drhook_snapshot` while the target runs. A step runs on the stop's thread, and DrHook continues the whole process for it, so the other threads run too: a breakpoint one of them hits may be the next stop. What is chosen holds for the one call: nothing stays selected.
- **A step runs to the next line of your code.** A step over runs the current statement, its calls included, to the next statement with a source line: a line with two statements, such as a `for` header, takes a step for each; compiler code with no line (a hidden sequence point, such as a loop's branch back) is passed over; from a method's last line the step returns to the line that called it. A step into stops at the first line of the first method it reaches that has a PDB; calls into code without one, such as the framework's, are passed over (Just My Code: DrHook marks each module with a PDB as your code when it loads). In an optimized module, a Release build or most libraries, a step over still ends on the next line, but a step into can stop in the framework, since the runtime does not let DrHook mark such a module as your code ([finding 136](poc/drhook-engine/findings/136-step-in-an-optimized-module.md)). A step in a frame with no PDB, such as framework code an exception stopped in, is one IL instruction. A step that another stop interrupts, such as a breakpoint inside the call it steps over, is given up when you continue, step again or end the session; until 2026-12-21 it stayed armed, and ending the session then crashed the debugger or left an attached target halted for good ([finding 137](poc/drhook-engine/findings/137-unfinished-step.md)). Until 2026-12-15 every step over or into was one IL instruction, so a step over `x += y;` stayed on its line: the switch from netcoredbg, which stepped by line, to DrHook.Engine at 1.8.1 had left line stepping undone ([finding 127](poc/drhook-engine/findings/127-line-stepping.md)).
- **Ask a running program through its diagnostics, a halted one through the debugger.** `drhook_snapshot` samples: at a stop every managed thread stands still, so each sample would show the same picture, and the runtime does not finish the request before it is let go. So it refuses this session's own target at a stop (`heldAtAStop`): continue it first, or read the stop itself. DrHook cannot see that another debugger, such as an IDE's, holds a program: such a snapshot answers `notAnswering` after 10 s. Its request then stays open until the runtime answers, and the next snapshot of that program waits for it. It is never cut, since on .NET 11 a closed connection cost the debugger its session when the hold lasted more than some 4 s ([finding 143](poc/drhook-engine/findings/143-snapshot-of-a-held-runtime.md)).
- **Nothing samples continuously.** The monitor beside each session counts garbage collections only, and costs nothing that could be measured. Sampling halts every managed thread at each sample and slowed a busy program by up to a quarter, so `drhook_snapshot` samples only while you ask.
- **On Windows, do not ask one program with two diagnostics tools at once.** Two requests that overlap can silence a .NET program's diagnostics until it is restarted: a fault in the runtime, on .NET 10 and 11 (finding 157). DrHook's own requests take turns, but dotnet-counters, dotnet-trace or Visual Studio do not take turns with them. The program runs on, and so does a debug session; `drhook_snapshot` then says `notAnswering`.
- **`notAvailable` is not null.** Optimized code (a Release build, the framework) does not keep a variable it has no more use for, and the runtime cannot read it then. `drhook_locals` marks it `notAvailable`, and a condition on it faults saying so. To read it, stop earlier in the method, or debug a Debug build.
- **A getter that does not return is a finding about the target, and the session says where it is stuck.** A condition's or a log message's getter has 10 s (ADR-020). When it has not returned, DrHook halts the target, reads where the getter's thread is, and asks the runtime to abort it. A spin ends then, and the stop is `conditionError` at the breakpoint, its `detail` naming the getter, its line and that it was aborted. What the runtime cannot abort is **held**: a `finally` block on any .NET, and on .NET 10 a sleep or a wait for a lock too. (.NET 11 aborted a sleep on macOS and Windows, and not on Linux.) The target stays halted (a logpoint's stop surfaces too), `currentState` and `drhook_locals` show the held thread (the getter's frames, `[evaluation]`, and the code it interrupted), and every reply carries `heldEvaluation`: the expression, the thread, its frames, and the ways on. While it is held a step, another evaluation and a capture are refused, and ICorDebug cannot detach. `drhook_continue` runs the target, and the evaluation ends if its code returns (a lock is freed, a sleep ends), told at that stop. Ending the session: a launched target's `drhook_stop` kills it and says why; an attached target's `drhook_stop` and any `drhook_detach` are refused, and `drhook_kill` ends the target. Letting go without a detach would end it on Windows and leave it frozen on Linux and macOS (probe 138). Another thread's stop during an evaluation, such as a breakpoint the getter's own code or another thread reaches, is passed over and told in `passedOver`, with how many times it came.
- **A target that starts threads while it collects can stall for seconds, under any debugger, on .NET 10.** On .NET 11.0.1 it did not, in 35 runs on omega. A new thread's first managed code is a patch of the runtime's own debugger, and until the thread's event is sent the runtime counts it as stopped at an unsafe place. A collection that comes meanwhile restarts the runtime and tries again, thousands of times. On omega (18 cores, macOS 27) that took 4 to 47 s under DrHook in every run of probe 129's target, and as long under Rider with its Monitoring off. Rider with Monitoring on did not stall in 5 runs. An EventPipe session of GC events opened beside DrHook shortens the stall: 5 of 50 launches with one had a beat over 1 s, the longest 2.1 s. The runners stall for at most 2 s. What you see: a target that makes no progress after a continue, its beats or log lines stopping for seconds and then going on; `drhook_snapshot` or `sample` shows the main thread in `GC.Collect` or an allocation, in `ThreadSuspend::SuspendEE`. DrHook opens such a session beside every debug session, so expect waits of up to about 2 s and not tens of seconds; `metrics.gc.waitedOnDebugger` counts them, and a wait that times out while a collection hangs so says it. Why the session shortens the stall is not established ([finding 129](poc/drhook-engine/findings/129-gc-stall.md), [finding 130](poc/drhook-engine/findings/130-eventpipe-session.md); filed upstream as [dotnet/runtime#139676](https://github.com/dotnet/runtime/issues/139676)).

## Running the tests

Every test project runs on **Microsoft.Testing.Platform (MTP)**: xUnit projects use `xunit.v3`, the integration suite uses `MSTest.Sdk`, and the repo-root `global.json` selects MTP as the `dotnet test` runner. Each test project builds to an executable, and `dotnet test` at the repo root runs the whole solution:

```bash
dotnet test                                                    # everything (needs the submodules, below)
dotnet test --project tests/Mercury.Tests                      # one project
dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~BasicSelect"   # one test
```

### Unit and conformance projects

| Project | Command | Count |
|---------|---------|-------|
| Mercury (W3C conformance + unit) | `dotnet test --project tests/Mercury.Tests` | ~4,700 |
| DrHook.Engine (unit) | `dotnet test --project tests/DrHook.Engine.Tests` | 230 |
| DrHook.Viz | `dotnet test --project tests/DrHook.Viz.Tests` | 74 |
| DrHook.Wire | `dotnet test --project tests/DrHook.Wire.Tests` | 7 |
| DrHook.Capture | `dotnet test --project tests/DrHook.Capture.Tests` | 1 |
| Mercury.Solid | `dotnet test --project tests/Mercury.Solid.Tests` | 25 |
| SkyOmega.Bcl | `dotnet test --project tests/SkyOmega.Bcl.Tests` | 12 |

Mercury's W3C suites need the test-data submodules first: `./tools/update-submodules.sh`. A built test project can also be run as its executable (e.g. `./tests/Mercury.Tests/bin/Debug/net10.0/Mercury.Tests --help`). xUnit tests skip at run time with `Assert.SkipWhen` / `Assert.SkipUnless` (xunit.v3), not `Xunit.SkippableFact`.

### Integration tests — `DrHook.Engine.IntegrationTests`

```bash
dotnet test --project tests/DrHook.Engine.IntegrationTests
#   --list-tests                                       # enumerate without running
#   --filter "FullyQualifiedName~AttachToMtpTarget"    # run one
#   --output Detailed                                  # verbose
```

The suite spawns its own debuggee targets and attaches via `DrHook.Engine`. `WorkerTest` drives drhook-mcp's supervisor instead, with the worker the suite's build carries in `worker/` (ADR-016 6.7): a session through a worker, records reaching the drains, drhook-mcp ending with a session open, and a target left running, then killed through its worker. The rest drive the engine, or the worker's session, in the test process itself, and CI runs them on all six platforms; a few are skipped where a platform has no such case, such as a deleted executable on Windows. Each has a 120 s limit (`testconfig.json`), so a hang fails with the test's name instead of stalling the run.

Their *targets* are debuggees, not suites:

- **`DrHook.Engine.IntegrationTargets.Mtp`**: a real MTP test app, launched with `--debug`. It is in the solution, so `dotnet test` also runs its single test directly (about 500 ms, then a natural exit). That's harmless.
- **`DrHook.Engine.IntegrationTargets.Vstest`**: the one **legacy VSTest** project left, kept so DrHook stays validated against the VSTest testhosts most .NET projects still use. Under MTP, `dotnet test` refuses VSTest projects, so this target is isolated: it is **not in the solution** (the integration suite's ProjectReference builds it), and its folder has its own `global.json` with no test runner. `TargetSpawn.Vstest` starts `dotnet test` *from that folder*, so it gets the legacy runner. To run it by hand: `cd tests/DrHook.Engine.IntegrationTargets.Vstest && dotnet test`.
- **`DrHook.Engine.IntegrationTargets.Snapshot`**: a console app the tests launch, or attach to. Its first argument picks a mode, each written for the test that uses it.
- **`DrHook.Engine.IntegrationTargets.Optimized`**: a console app built optimized in every configuration, for what a debugger does in a Release build's code (finding 136).
- **`DrHook.Engine.IntegrationTargets.Flawed`**: a console app flawed on purpose (ADR-020): getters that sleep, spin, spin in a `finally` block, or return late, and a second thread whose breakpoint comes while an evaluation runs.

### Inspection-robustness fault probes (ADR-014)

The ref-struct inspection fault closed by [ADR-014](docs/adrs/drhook/ADR-014-inspection-fault-containment.md) has a dedicated repro/localizer in `poc/drhook-inspection-robustness/` — separate from the numbered probe corpus below:

```bash
cd poc/drhook-inspection-robustness
dotnet run --no-cache --file adr014-faultrepro-smoke.cs -- adr014-faultrepro-target.cs <Type> <step>
#   <Type> = NormalBox | PlainRef | Mimic        <step> = args0 | args1 | expand_all | f:<field>
```

Each run attaches, breaks in `<Type>.Touch`, and inspects `this` (`Mimic` is a `BindingTable`-shaped ref struct). The dir README has the shape matrix and the size-law finding.

## PoC probes and findings

The substrate is backed by a probe corpus in `poc/drhook-engine/` — `NN-name-smoke.cs` driver scripts plus optional `NN-name-target.cs` targets, each documenting one falsifiable epistemic act. Numbered ranges:

- **02–40**: pre-substrate-independence probes; baseline ICorDebug interop validation. (PASS at HEAD on macOS/arm64.)
- **41–46**: ADR-007 Phase 1 + Phase 2 substrate-correctness probes (anomaly injection, dispose-during-resume race, pause/stopping race, detach-exit race, worker exception, MTP / legacy-VSTest promotion meta-probes). Complete.
- **47**: external target death (ADR-007 Phase 1 extension; ADR-008 Layer-2 guard).
- **48 / 48b / 48c**: multi-session investigation (led to ADR-008 framing).
- **49–54**: ADR-008 Phase 0 process-lifecycle ground truth probes (signal disposition, ignoring targets, tight CPU loop, default disposition, process tree).
- **55**: substrate two-stage escalation (ADR-008 Increment 1).
- **56**: break-stopped Dispose (ADR-008 Increment 1b).
- **57**: target-defined exception hierarchy (ADR-010 Increment 6).
- **58**: logpoint template typed-arithmetic validation (ADR-010 Increment 7).
- **88**: UI liveness by dispatcher drain — a `File.Delete(sentinel)` job queued by func-eval is drained by an idle Avalonia app and NOT by a managed- or native-hung one (`poc/avalonia-hang-target` is the hang-on-demand fixture). Findings 88 (dbgshim `EnumerateCLRs` SEGV on Metal apps) and 89 (Borrowed detach leak) were found running it.
- **87**: the dual-reaper race guard — `TargetIsHostChild` fires for a `Process.Start`ed child and not for a `/bin/sh`-parented one; `87-wait-interposer.c` is the `waitpid`/`wait4`/`waitid` tracer that found the second reaper (finding 87).
- **100–107**: ADR-016 debugger resilience. 100 is the kill and crash boundary (findings 100, 104, 105), 101 the platform facts, 102 the natural ends, 106 the debugger in a worker process with a supervisor that recovers from losing it (Step 5). 107 asks whether the runtime's diagnostics-port pause (`DOTNET_DiagnosticPorts=<path>,connect,suspend`) could replace the Linux launch shell: it holds the target before its first managed code, but every .NET child inherits it and waits forever with nobody listening, so the shell stays (finding 107; Linux only, needs `Microsoft.Diagnostics.NETCore.Client`).
- **108**: ADR-017 Step 2, Rider as the reference for debugging a process tree. `108-rider-child-hold/` is a supervisor, a worker and a grandchild that each record their environment, loaded assemblies and `Debugger.IsAttached` from their first managed code; `108-rider-child-hold-read.sh` reads their sockets, debugger pipes and ancestry (macOS, read-only). Rider's "Attach to child .NET processes" holds each child with the diagnostics-port pause (`rider_autoattach/<guid>,connect,suspend`), with the listener in Rider's backend and one debugger worker per process (finding 108). Run the project from Rider; it is not in the solution.
- **109**: ADR-017 Step 3, probe 107's modes on Linux, macOS and Windows through an observation layer per platform (`/proc`; libproc and sysctl; `System.Diagnostics.Process`), with a named-pipe reverse server on Windows. The pause holds and spreads the same way on all three; a held target ends differently (Windows runs on to main) and the startup handshake differs (semaphores, FIFOs, a named event) (finding 109). Rev 1 hung on macOS on a synchronous `Socket.Accept` at close; rev 2 accepts with `AcceptAsync`, as `DebugStateServer` does.
- **113**: ADR-016 6.7, what a worker per session costs at its start. Probe 106's worker and target, unchanged, run 5 sessions per fresh worker, Debug and Release; each phase is timed from the command to its answer. A worker per session adds 43 to 141 ms to a session at the median, on omega, omega-ubuntu and omega-windows (finding 113).
- **114**: ADR-016 6.7's design, what a worker's own copy of the build costs. drhook-mcp's whole Debug output (92 files, 37 MB, an upper bound on the worker's) is copied 20 times into DrHook's directory, file by file, then checked and deleted. A copy takes 4 to 33 ms at the median on omega, omega-ubuntu and omega-windows, 8 to 26 % of a worker's start-up (finding 114). The copy was then dropped before it was built (2026-11-21): a change reaches DrHook by disconnect, rebuild, reconnect, and the worker runs from `worker/` beside drhook-mcp.
- **115**: ADR-016 6.7, finding 86's lock with a worker per session. A target built for .NET 9 and one built for .NET 10, each launched to a breakpoint through drhook-mcp's supervisor, then in one process as the control. Through the supervisor each worker locked to its own target's version and both stopped; in one process the second launch was refused (finding 115, omega).
- **116**: ADR-016 6.8, how long a worker takes to answer a health request. drhook-worker is started as drhook-mcp starts it and spoken to directly: a health request every 20 ms, 150 or more per phase, idle, during launches to a breakpoint and while a continue waits; then the worker is asked to exit during the wait. Every request was answered within 6 ms on omega, omega-ubuntu and omega-windows (18 ms with a process watcher polling beside it), so the 5 s bound is kept. The exit showed the worker's end waiting behind the continue, up to its 30 s bound; the end now cancels that wait, and the worker exits 84 to 265 ms after its exit request (finding 116).
- **117**: ADR-016 6.4, CTRL+BREAK to a target on a console of its own, as every target DrHook launches on Windows has. No debugger: a sender started as drhook-mcp starts a worker sends CTRL+BREAK to targets launched as `WindowsSpawn` launches them, with `CREATE_NEW_PROCESS_GROUP` added, either itself (leaving its console for the target's, then returning to its parent's) or through a helper process that attaches and sends. On omega-windows, 80 of 80: a handler ran within 0.5 ms of the send, a target without one ended `0xC000013A`, and neither the sender nor its parent received the event; the sender was off its console about 1 ms, and a helper took about 43 ms (finding 117).
- **121**: ADR-016 Step 2 and 6.1, a test run's end, through drhook-mcp itself (an MCP client over stdio, a worker per session): a failing test under MTP (launched) and under VSTest (`dotnet test` with `VSTEST_HOST_DEBUG=1`, the testhost attached), and DrHook's own integration-test host debugging a target of its own; each stopped in its test, its breakpoints cleared, and continued to the end of the run. On omega, omega-ubuntu, omega-windows and elite, 60 of 60 sessions each: every run ended by itself and reported. With no exception filter armed, every phase of every exception stopped the session, 8 or more times per run ([finding 121](poc/drhook-engine/findings/121-test-run-end.md)).
- **122**: ADR-016 6.2 and 6.3, the owned end and Abandon, through drhook-mcp as probe 121 is: a launched flooding target with a handler that cancels its work, without one, as a Generic Host, or refusing its exit request, ended by `drhook_stop` while running or held at a breakpoint, and by `drhook_kill` while running or stopped. On omega, omega-ubuntu, omega-windows and elite, and on the six runners, 90 of 90 sessions each: each end as decided, every kill while stopped. Each kill reported a `WorkerSilentBreak` that was not a fault until `05b7503`, and none since ([finding 122](poc/drhook-engine/findings/122-owned-end.md)).
- **123**: the Linux x64 CI hang of `ConcurrentPauseStopTest`'s MTP variant in its session's `Dispose`: the test's sequence against the same target, with `Dispose` placed 0 to 1,000 µs after the last Resume, so its `Stop` races the target's next exception callback; a watchdog prints a hung step's stacks from inside the process. 630 of 630 returned on omega and omega-ubuntu, alone and under CPU load, and 1,680 of 1,680 on the Linux and macOS runners, Linux x64 with `/tmp` in memory and Mercury.Tests beside it; with the test alone on the runners, 0 of 400 hung ([finding 123](poc/drhook-engine/findings/123-dispose-in-the-flood.md)).
- **124**: the macOS x64 CI failures of `ExceptionStopDefaultTest`: its first sequence, with no exception breakpoint, the MTP target's 50 caught throws timed and its end awaited 300 s. Every target ended, 80 of 80; on the macOS x64 runner 48.6 to 85.9 s after the Break's resume, later than the test's 30 s, at about 1 to 1.6 s a throw (about 0.25 s on the macOS arm64 runner, 90 ms on omega, 12 ms over the loop's own 10 ms on the Linux runners). Started hosted by `dotnet` instead of through its apphost, the target costs 55 to 82 ms a throw on the macOS runners and ends after 3.2 to 5.1 s ([finding 124](poc/drhook-engine/findings/124-exception-flood-pace.md)).
- **125**: the Linux arm64 CI timeout of `TeardownOrderTest`: the test's launch and stop, attempt after attempt, with a watchdog that has the held target's runtime write a dump. Two launches hung on omega-ubuntu in 3,408 attempts, none in 2,000 on omega and the Linux and macOS runners. Both dumps of the second hang, read with gdb while both processes were alive, show the cause in the .NET runtime's debugger transport. A `SYNC_COMPLETE` the target sent while its session was still opening took a message id but was never written to the pipe. So mscordbi never reports CreateProcess, the target waits stopped, and the launch's cleanup waits for ever in `ICorDebugController::Stop`, which mscordbi never bounds. Not reported upstream, by Martin's decision ([finding 125](poc/drhook-engine/findings/125-teardown-order-loop.md)).
- **126**: whether a breakpoint removed at a stop still stops the session. A target's threads loop through one line, and the breakpoint there is set, hit and removed, and the stops after the removal are counted; one is also set and removed before its module has loaded. Before the fix, with 8 threads, ICorDebug delivered after a removal the hits other threads had made before it, and they surfaced as Breakpoint stops, 268 in 46 of 50 removals; with one thread a removal held. The pending one was not removed, and stopped the session 6,654 times in the next second. After `9d9dc7e`, no stop came after a removal ([finding 126](poc/drhook-engine/findings/126-removed-breakpoint.md)).
- **127**: where a step over, into and out lands, once a step over or into runs over its statement's IL range (`StepRange`) instead of one IL instruction. On the Snapshot target from `SNAPSHOT_HERE`: over to the end of `Compute` and back to `Main`, into `Scan` past the framework's `AsSpan`, round the `for` header, out. Without Just My Code a step into stopped in `AsSpan`, which has no PDB, and took nine IL steps out; with it, and with the method's hidden code in the ranges, every step lands on the next line of the user's code ([finding 127](poc/drhook-engine/findings/127-line-stepping.md)).
- **128**: which of a target's process metrics can be read at a stop, at what cost, and what the reading does to the target. On omega the BCL's `Process` read a stopped target's working set and thread count in 0 to 3 ms, matching the target's own; its private bytes read 0 on macOS. A func-eval of `GC.CollectionCount` gave the target's own counts in 0 to 33 ms, and the target's other threads ran while it did. A target with a thread spinning in a tight loop sometimes made no progress after a continue, for 5 s to more than 60 s: its GC waited in `SuspendEE`'s branch for a debugger that has stopped a thread at an unsafe place, though DrHook had continued; without a debugger it never did ([finding 128](poc/drhook-engine/findings/128-process-metrics.md)).
- **129**: what a debugged target needs, to stall in its GC as probe 128's did. Eight cases cross a thread spinning with no call, with a call, or none; a new thread each beat or none; and a breakpoint stop each beat, none, or no debugger. On omega every case with a new thread each beat stalled under DrHook, 20 runs of 20, beats of 4 s to 41 s, with or without a stop and with or without the spinning thread; with no new thread, or no debugger, no beat took over 2 ms. The new thread waits at the runtime debugger's patch at its first managed code while the GC backs off for a thread at an unsafe place. On the test runners (.NET 10.0.16, 3 or 4 cores) only macOS x64 stalled over 1 s, 3 runs of 18, up to 2 s; a new thread's beat took tens to hundreds of milliseconds under a debugger everywhere. Rider, the oracle, stalled as DrHook does once its Monitoring was off (3 of 3, up to 36.8 s), and not with it on (0 of 5): its Monitoring starts the target through a diagnostic port. Traces of GC events show every collection restarting the runtime thousands of times while it suspends it ([finding 129](poc/drhook-engine/findings/129-gc-stall.md)).
- **130**: what in an EventPipe session shortens finding 129's stall. Probe 129's target waits at a go-file while the probe opens a session through DrHook's `DiagnosticsClient`; six cases cross DrHook or no debugger with a session of GC events, of exception events only, of the `System.Runtime` counters, or none. Under DrHook, GC events: 0 of 3 stalled, longest beats 146 to 976 ms, every collection still backing off (up to 9,068 restarts in one suspension); no session, an open session of exception events, and the counters (which delivered 1 event, so another open session): 3 of 3 each, up to 47 s. Without a debugger the GC events cost about a millisecond a beat (3.4 ms against 2.2 ms) ([finding 130](poc/drhook-engine/findings/130-eventpipe-session.md)).
- **131**: how a session of GC events is open before a launched target's first statement (ADR-019). Six ways in the repository, and a seventh, opened while dbgshim's startup callback holds the runtime, in an engine variant kept as a record. The seventh was open before the entry-module hold and saw collection 1 in 20 of 20 launches on macOS, Linux and Windows. Asked as the launch returns it lost the race on omega, 10 of 10; asked at the hold it missed the first collections; `DOTNET_DefaultDiagnosticPortSuspend` hangs the target's own .NET children. The session's counts and heap size equal the target's own ([finding 131](poc/drhook-engine/findings/131-monitor-at-launch.md)).
- **132**: whether an attach to a target that starts threads as it collects succeeds with a session of GC events opened first. On omega 3 of 5 attaches reached their breakpoint without it, with beats up to 34.6 s, and 5 of 5 with it, up to 1.6 s. In all 22 attaches on three systems no stop came by itself, so each waited 5 s before it asked for a pause ([finding 132](poc/drhook-engine/findings/132-monitor-at-attach.md)).
- **133**: when the monitor has a collection's events, if the target stops just after it (ADR-019). Each of 300 collections on omega, omega-ubuntu and omega-windows was there while the target was held, up to 85 ms after the stop on macOS and Linux and up to 249 ms on Windows, and none was counted at a wrong stop. Read with TraceEvent, the last collection before a stop was always missing: it keeps the newest events until later ones arrive. During a stall the monitor tells how long a collection has been waiting on the debugger ([finding 133](poc/drhook-engine/findings/133-monitor-latency.md)).
- **134**: whether the monitor makes launches that never stop (finding 125) more frequent. It does not: on omega-ubuntu 1 of 7,802 launches with it hung, and 14 of 15,624 without it. Attaching while the runtime is held, as on Windows, did not end them, 5 of 11,800, and was not kept ([finding 134](poc/drhook-engine/findings/134-launch-hang-rate.md)).
- **135**: which targets stop by themselves when `drhook_attach` attaches, and what its wait of 5 s for that stop cost. Only a target that calls `Debugger.Break()` does. A target that waited for a debugger and then worked once had its work missed in 5 of 5 attaches, since it ran on with no breakpoint set; with the pause asked at once it was stopped at in 55 of 55 on three systems, and an attach to a running target takes 0.4 s instead of 5.4 s ([finding 135](poc/drhook-engine/findings/135-attach-first-stop.md)).
- **138**: what a getter that does not return does to a session, and what a debugger can do about it (ADR-020). On omega, omega-ubuntu and omega-windows: the runtime's abort ends a spin in about 0.5 s; it cannot end a sleep, a wait for a lock or a loop in a `finally` block, and an eval it cannot end refuses the detach (`0x80131C18`). A getter that returns late ends as aborted when it returns. A native wait is aborted on Linux and macOS, not on Windows. A halt during the eval shows where the thread is. Another thread's breakpoint during an eval was taken as the eval's end, which left the eval outstanding. And a debugger that dies with no detach leaves a running target frozen at its next debug event on Linux and macOS (a thread's start or end, or with the monitor its next collection), and ends it on Windows ([finding 138](poc/drhook-engine/findings/138-eval-timeout.md)).
- **141**: what happens to a breakpoint set in a running, watched target just as its module loads. On omega 65 of 3,000 stayed pending for good, though their module was loaded and its code ran, and once the walk through the modules crashed the debugger. With the target halted for the change, none was lost.
- **143**: what it costs a target at a stop that a trace session is asked of its runtime, and that the asker gives up. On .NET 11 a closed connection lost the debugger its session when the hold lasted 6 s or more: 15 of 24 times on omega, 6 of 120 on zbook, not once in 96 on omega-windows. Left open it lost none, and neither did `drhook_snapshot` as it is now. The second part, `143-a-thread-that-ends-while-held.cs`, shows what the time is for: the runtime's tiering worker ends itself after 4 s idle, also in a held target. Without that thread, or with one that stays, nothing was lost ([finding 143](poc/drhook-engine/findings/143-snapshot-of-a-held-runtime.md)).
- **147**: what a long run of sessions leaves behind. 1,000 sessions on each of omega, omega-ubuntu and omega-windows, ending in five ways: all as expected, and drhook-mcp's threads and handles level off by 400. On Linux and macOS every program that DrHook ended had left its runtime's files in the temporary directory; they are deleted now ([finding 147](poc/drhook-engine/findings/147-many-sessions.md)).
- **148**: which lock a thread waits for, and who holds it, in a program that hangs. .NET 10 tells what a thread waits for; .NET 11 answers with nothing and no error. Who holds an object's lock is told on both, and the awaited object is among the thread's own variables ([finding 148](poc/drhook-engine/findings/148-who-holds-the-lock.md)).
- **151**: a `.pdb` of another build beside the program, as `dotnet run x.cs` leaves it after an edit. It is passed over, and the right one is read at the path the module names ([finding 151](poc/drhook-engine/findings/151-symbols-of-another-build.md)).

Probes call `DrHook.Engine.DebugSession` directly (not the MCP tool layer), so the ADR-010 Tier 1 rename does not affect them.

Run probes with `dotnet run --no-cache <probe-smoke.cs> <target>` from `poc/drhook-engine/`. `--no-cache` matters — file-based-app re-runs use a cached build by default, which can mask engine source edits ([feedback_filebased_app_stale_cache](.claude/projects/-Users-bemafred-src-repos-sky-omega/memory/feedback_filebased_app_stale_cache.md)). Probes 02–06 need a live .NET PID; probes 07+ spawn their own target. `DBGSHIM_PATH` is not required on a machine that has built `DrHook.Engine` once — both the engine's `DbgShim.Resolve` and the probes' local `ResolveDbgShim` walk the per-RID NuGet cache automatically.

## ADR cross-references

- [ADR-006](docs/adrs/drhook/ADR-006-drhook-engine.md) — DrHook.Engine substrate; substrate-independence at 1.8.2. **Accepted.**
- [ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) — substrate-correctness arc. **Accepted.** Phase 1 Complete, Phase 2 Complete, Phase 3 Superseded (by ADR-009 → ADR-010), Phases 4-6 Closed (substrate proved runner-agnostic), Phase 7 (MCP surface cleanup) subsumed by ADR-010 Tier 1, Phase 8 Complete (12/12 CI), Phase 9 Open (cross-platform campaign).
- [ADR-008](docs/adrs/drhook/ADR-008-process-lifecycle-discipline.md) — natural-exit-by-default, explicit `Abandon` for forced termination; SIGTERM-then-SIGKILL escalation. **Completed.** Its Decisions 1 and 3 are superseded by [ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md) 6.2 and 6.3 (2026-11-20): no kill as the fallback of `drhook_stop`, and `drhook_kill` stops the target before it kills it.
- [ADR-010](docs/adrs/drhook/ADR-010-mcp-tool-surface-redesign.md) — MCP tool surface redesign. **Accepted.** Tier 1 (this rename pass) shipped; Tier 2 (substrate-verification tools) and Tier 3 (substrate-addition tools) land in successor increments.
- [ADR-011](docs/adrs/drhook/ADR-011-lifecycle-console-dashboard.md) — debug-session lifecycle (stop / detach / kill) + debuggee console-I/O isolation + the dashboard seam. **Accepted.**
- [ADR-012](docs/adrs/drhook/ADR-012-debug-state-surfaces.md) — debug-state surfaces: a surface-agnostic model + human views (console / TUI / Avalonia) over a Unix-domain-socket transport. **Proposed; Phases 1–2 built (2026-06-26)** — the model + transport + first console view (`DrHook.Wire` / `DrHook.Viz` / `DrHook.Viz.Console`), dogfooded end-to-end. See [Debug-State Visualization](#debug-state-visualization-adr-012-phase-2).

## Key Principle

DrHook closes the gap between "what the code says" and "what the code does." When those diverge, reading the code harder doesn't help — only observation does. This is the EEE methodology applied to debugging: move from Emergence (unknown unknowns) to Epistemics (observed knowns) before Engineering (fixes).
