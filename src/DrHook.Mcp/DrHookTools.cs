using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Diagnostics.NETCore.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Diagnostics;

namespace SkyOmega.DrHook.Mcp;

// The 26 tools. The session's tools run in the session's debugger worker (ADR-016 6.7): each passes its arguments to
// the supervisor, which relays them, and returns the worker's answer, which is the session's own result. The
// observation tools and the drains run here.
[McpServerToolType]
public sealed class DrHookTools
{
    private readonly Supervisor _supervisor;

    // What drhook_launch and drhook_attach, the two tools that start a session, both tell (ADR-016 6.7, 6.8).
    private const string ASessionRunsInAWorker =
        "The session runs in a debugger worker of its own (ADR-016 6.7): any session tool may instead answer " +
        "status: workerDiscarded, or stoppedReason: debuggerLost, and the session is then over; the next " +
        "drhook_launch or drhook_attach starts afresh (ADR-016 6.8). Once the target has ended, by itself or killed from " +
        "outside, the next session tool, a launch or an attach too, does nothing and answers stoppedReason: processExited with how it " +
        "ended (targetExit): drain the console and logs, and ask again.";

    public DrHookTools(Supervisor supervisor)
    {
        _supervisor = supervisor;
    }

    private async Task<string> Session(string tool, JsonObject args, CancellationToken ct) =>
        (await _supervisor.CallAsync(tool, args, ct)).Result!;

    private async Task<IEnumerable<ContentBlock>> SessionImage(string tool, JsonObject args, CancellationToken ct)
    {
        WorkerAnswer answer = await _supervisor.CallAsync(tool, args, ct);
        if (answer.Result is { } failure) return [new TextContentBlock { Text = failure }]; // the worker could not answer
        if (answer.Png is null) return [new TextContentBlock { Text = answer.Caption ?? "" }]; // no session / capture failed — text only
        return
        [
            new TextContentBlock { Text = answer.Caption ?? "" },
            new ImageContentBlock { Data = Convert.ToBase64String(answer.Png), MimeType = "image/png" },
        ];
    }

    // ─── Observation layer (EventPipe) ──────────────────────────────────────

    [McpServerTool(Name = "drhook_processes"), Description("List running .NET processes available for inspection.")]
    public async Task<string> Processes(CancellationToken ct)
    {
        var attacher = new ProcessAttacher();
        try { return (await attacher.ListDotNetProcessesAsync(ct)).ToJson(); }
        // Not an empty list: that would say that nothing runs.
        catch (TimeoutException e) { return new JsonObject { ["status"] = "error", ["message"] = e.Message }.ToJsonString(); }
    }

    [McpServerTool(Name = "drhook_snapshot"), Description(
        "Capture a summarized observation of a running .NET process via EventPipe. " +
        "It does not hold the process; the sampler pauses its managed threads for a moment at each sample. Returns structured summary " +
        "with thread states (each thread's state and the innermost named frame it is at), " +
        "collapsed stacks (one entry per distinct managed stack, naming the threads in it), " +
        "hotspots, exceptions, GC and lock-contention counts, and anomaly flags. The threads are those the sampler saw: a thread with no managed frame for the whole capture (an idle finalizer, a native thread) is never sampled and is not listed. " +
        "This is for a program that runs. This session's own target is refused while it is at a stop (status: heldAtAStop): drhook_threads shows its threads there, " +
        "with lines and the locks they wait for. " +
        "A process that another debugger holds at a stop does not answer either: its managed threads stand still, so there is nothing to sample. " +
        "A runtime that does not answer within 10 s is told as status: notAnswering, with what can cause it; the request stays open until it answers, and the next snapshot of that process waits for it. " +
        "Requires a hypothesis: state what you expect BEFORE inspecting.")]
    public async Task<string> Snapshot(
        [Description("Target process ID")] int pid,
        [Description("What you expect to observe. Required — forces epistemic discipline.")] string hypothesis,
        [Description("Trace duration in milliseconds")] int durationMs = 2000,
        CancellationToken ct = default)
    {
        // Not asked at all: every managed thread stands still, so there is nothing to sample, and the runtime does not finish the
        // request before it is let go (finding 143).
        if (_supervisor.HeldAtAStop(pid) is { } held)
            return new JsonObject
            {
                ["status"] = "heldAtAStop",
                ["pid"] = pid,
                ["hypothesis"] = hypothesis,
                ["message"] = $"Process {pid} is this debug session's target, {held}. Its managed threads stand still, so there is nothing to sample. " +
                              "drhook_threads shows where each one is and what it waits for; drhook_continue with waitForBreakpoint=false lets it run, and a snapshot can be taken then.",
            }.ToJsonString(OperatorJson.Options);

        var inspector = new StackInspector();
        try
        {
            var snapshot = await inspector.CaptureAsync(pid, durationMs, hypothesis, ct);
            return snapshot.ToJson();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new JsonObject
            {
                ["status"] = ex is RuntimeNotAnsweringException ? "notAnswering" : "error",
                ["pid"] = pid,
                ["hypothesis"] = hypothesis,
                ["message"] = ex is ServerNotAvailableException
                    ? $"Process {pid} has no .NET diagnostics server to ask: it is not running, is not a .NET process, or was started with DOTNET_EnableDiagnostics_IPC=0. {ex.Message}"
                    : ex.Message,
            }.ToJsonString(OperatorJson.Options);
        }
    }

    // ─── Stepping layer (DrHook.Engine / ICorDebug) ─────────────────────────

    [McpServerTool(Name = "drhook_launch"), Description(
        "Launch a NEW .NET executable under debugger control, set a breakpoint, and run to it. " +
        "DrHook owns the process (Owned session): it starts it, and drhook_stop or its own end finishes the session. " +
        "The process starts paused, breakpoints are set, then execution continues to the first hit. " +
        "Use this for console apps, prebuilt test wrappers, or any .NET executable. " +
        "A breakpoint that is not hit within 2 minutes ends the wait, not the program: the reply says that it runs on, watched, and drhook_continue waits on, drhook_pause halts it, or drhook_stop ends it. " +
        "A launch whose .NET runtime gives the debugger no answer within 10 s is ended and made once more by itself, before any of the program's " +
        "code has run; the reply says so in launchedAgain. " +
        "The reply's monitor field says whether the target's garbage collections are watched (metrics.gc). " +
        "To debug a test, attach to the testhost child with drhook_attach; project-aware launch directly from a " +
        ".csproj (dispatching MTP / VSTest internally) is planned — ADR-010 Tier 3. " +
        ASessionRunsInAWorker)]
    public async Task<string> Launch(
        [Description("Executable path (e.g. 'dotnet' or '/path/to/app'). A name without a slash is looked up on DrHook's PATH; a path with one is used as given, relative to cwd. A program that cannot run fails the launch before anything is spawned, with the operating system's error for it.")] string program,
        [Description("Arguments as JSON array (e.g. [\"exec\", \"/path/to/app.dll\"])")] string[] args,
        [Description("Source file path for the initial breakpoint")] string sourceFile,
        [Description("Line number for the initial breakpoint")] int line,
        [Description("What you expect to observe at this breakpoint")] string hypothesis,
        [Description("Working directory (optional, defaults to current)")] string? cwd = null,
        [Description("Environment variables as KEY=VALUE strings, merged onto the inherited environment (e.g. [\"DOTNET_JITMinOpts=1\", \"DOTNET_ReadyToRun=0\"], with which no code of a Release build is optimized). Launch/Owned only — an attached target's environment is fixed at its own start.")] string[]? env = null,
        CancellationToken ct = default)
    {
        JsonObject? envObject = null;
        if (env is { Length: > 0 })
        {
            envObject = new JsonObject();
            foreach (var entry in env)
            {
                var eqIndex = entry.IndexOf('=');
                if (eqIndex > 0)
                    envObject[entry[..eqIndex]] = entry[(eqIndex + 1)..];
            }
        }

        return await Session("drhook_launch", new JsonObject
        {
            ["program"] = program,
            ["args"] = new JsonArray(args.Select(a => (JsonNode?)a).ToArray()),
            ["cwd"] = cwd,
            ["sourceFile"] = sourceFile,
            ["line"] = line,
            ["hypothesis"] = hypothesis,
            ["env"] = envObject,
        }, ct);
    }

    [McpServerTool(Name = "drhook_attach"), Description(
        "Attach to an ALREADY-RUNNING .NET process by PID (Borrowed session — the target survives when the session ends; " +
        "on Windows the detach can, rarely, close one handle of a target that is opening handles at that moment, see drhook_detach). " +
        "With sourceFile and line it sets a breakpoint, runs to it and halts there: drhook_step_over advances. Without them it halts the program at " +
        "once, wherever each of its threads is: for a program that hangs, which reaches no breakpoint. drhook_threads shows its threads then. " +
        "A target that waits for a debugger, as a test host under VSTEST_HOST_DEBUG=1, can stop first at a Debugger.Break() of " +
        "its own: stoppedReason is then debuggerBreak, and drhook_continue goes on to the breakpoint. " +
        "Prefer drhook_launch when you control process startup. Use drhook_processes to discover PIDs. " +
        "The reply's monitor field says whether the target's garbage collections are watched (metrics.gc). " +
        ASessionRunsInAWorker)]
    public async Task<string> Attach(
        [Description("Target process ID to attach to")] int pid,
        [Description("What you expect to observe at this stop")] string hypothesis,
        [Description("Source file path for a breakpoint to run to. Leave out, with line, to halt the program at once")] string? sourceFile = null,
        [Description("Line number for that breakpoint")] int? line = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_attach", new JsonObject
        {
            ["pid"] = pid, ["sourceFile"] = sourceFile, ["line"] = line, ["hypothesis"] = hypothesis,
        }, ct);
    }

    [McpServerTool(Name = "drhook_step_over"), Description(
        "Step over the current line — execute it without descending into any method calls on it, to the next " +
        "statement with a source line; a line with two statements, as a for header, takes a step for each, and from " +
        "a method's last line the step returns to the line that called it. " +
        "Returns the new stop's location and stack; drhook_locals reads its variables. This is the core inspection tool — " +
        "Claude Code narrates execution line by line in the terminal. Contrast with drhook_step_into, which " +
        "descends INTO the call on the current line.")]
    public async Task<string> StepOver(
        [Description("What you expect on the next line (optional but valuable)")] string? hypothesis = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_step_over", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_step_into"), Description(
        "Step INTO the method call on the current line. Descends into the callee, stopping at its first line. " +
        "Use this to follow execution into a method — e.g. entering a recursive call " +
        "or a library method to see what happens inside. A step stops only in code that has a PDB " +
        "and is not optimized (Just My Code): a call into other code, such as the framework's, is passed over, and the " +
        "step goes on into your code. Contrast with drhook_step_over which steps OVER calls.")]
    public async Task<string> StepInto(
        [Description("What you expect inside the method (optional but valuable)")] string? hypothesis = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_step_into", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_step_out"), Description(
        "Step OUT of the current method, returning to the caller frame. " +
        "Use this to escape deep call stacks — e.g. after stepping into a recursive " +
        "call, step-out returns to the frame that made the call.")]
    public async Task<string> StepOut(
        [Description("What you expect at the return site (optional but valuable)")] string? hypothesis = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_step_out", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_continue"), Description(
        "Resume execution. If waitForBreakpoint is true (default), waits for the next stop of any kind (a breakpoint, an unhandled " +
        "exception, the program's end) and returns the stopped state; after 2 minutes without one it answers that the program runs on, watched. If false, returns immediately " +
        "with status 'running' — use drhook_pause to interrupt later. While it runs, logpoints log and the stops " +
        "DrHook resumes by itself are resumed; a stop that comes is held, and the next continue, step or pause " +
        "reports it instead of acting. Breakpoints can be set, removed and cleared meanwhile: the target is halted for the " +
        "change and runs on. With an evaluation held (heldEvaluation, ADR-020) the continue runs the target, " +
        "and the evaluation ends if its code returns, told at that stop.")]
    public async Task<string> Continue(
        [Description("What you expect at the next breakpoint (optional but valuable)")] string? hypothesis = null,
        [Description("If true (default), wait for a breakpoint hit. If false, return immediately for use with drhook_pause.")] bool waitForBreakpoint = true,
        CancellationToken ct = default)
    {
        return await Session("drhook_continue", new JsonObject
        {
            ["hypothesis"] = hypothesis, ["waitForBreakpoint"] = waitForBreakpoint,
        }, ct);
    }

    [McpServerTool(Name = "drhook_pause"), Description(
        "Halt a running process: every thread stops where it is. At a stop it is refused: the target is halted " +
        "already. drhook_threads then shows where each thread is and what it waits for, and drhook_locals reads the variables of the " +
        "thread and frame you name. No one thread stopped it, so a Pause stop has no location of its own and cannot be stepped; to stop on a " +
        "thread, set a breakpoint and continue to it. If a " +
        "breakpoint or another stop comes first, the result is that stop, with its thread.")]
    public async Task<string> Pause(
        [Description("What you expect to find when execution is interrupted (optional but valuable)")] string? hypothesis = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_pause", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_break_source"), Description(
        "Add a source breakpoint at a specific file and line, optionally gated by a policy. " +
        "Multiple breakpoints per file are supported — each call adds to the set. " +
        "A line where no statement starts binds to the next line where one does, given as boundLine. When no loaded " +
        "module's PDB names the file, the status is 'pending': the breakpoint binds when a module built from that file " +
        "loads, and a wrong path never binds. A file a loaded module was built from, with no statement at or after the " +
        "line, is refused. " +
        "Debug a Debug build where you can. In a Release build some statements have no place in the compiled code, and a breakpoint at one " +
        "is not hit. The target then stops when the runtime has compiled the method, before that code runs, as breakpointWithoutPlace, and the " +
        "reply names lines near it that have a place; of a method compiled already, the breakpoint is refused. mayBeOptimized: true in the reply " +
        "says that hits can also be missing in silence: a hot method is built into its callers, and a breakpoint in it is not hit there. Launch " +
        "with " + DebugSession.Unoptimized + " in env against that. " +
        "Optional policy parameters: 'condition' is a C# expression evaluated each hit (the breakpoint " +
        "only surfaces when it evaluates true); 'hitCount' fires only on the Nth matching hit; " +
        "'logMessage' is a template like 'v={value}' rendered per hit and emitted as a structured " +
        "LogRecord (pair with suspend='none' for a non-stopping logpoint); 'suspend' set to 'none' " +
        "fires the policy's actions without stopping. Use drhook_continue to run to the breakpoint. " +
        "A getter a condition or a log message calls has 10 s to return (ADR-020). One that does not is a finding about " +
        "the target: DrHook halts it, reads where the getter is, and aborts it. Aborted, the stop is conditionError at the " +
        "breakpoint, with where the getter was. Not abortable (a finally block; on .NET 10 a sleep or a lock too), the evaluation is held: " +
        "the target stays halted, a logpoint's stop surfaces too, and every reply carries heldEvaluation (the thread, " +
        "where it is held, the ways on) until it ends. While a condition or a log message runs code of the target, the target's other threads stand still, " +
        "and one that comes to a stop of its own keeps it: that stop is judged and told next (ADR-023). When the evaluated " +
        "code needs another thread (a lock, a task, the thread pool) the others run, and the reply says so in " +
        "othersRanForAnEvaluation: the target has then gone on while it was looked at. Only when the code needs a thread " +
        "that itself stands at a stop are stops passed over, and told in passedOver with how many times. A condition that " +
        "reads variables and fields runs no code and disturbs nothing.")]
    public async Task<string> BreakSource(
        [Description("Absolute path to the source file")] string sourceFile,
        [Description("Line number for the breakpoint")] int line,
        [Description("Optional C# condition (e.g. 'value == 3', 's.Length > 0', 'day == DayOfWeek.Friday', 'order.Customer?.Name == null', 'name.StartsWith(\"A\")'). Has access to locals + arguments of the current frame. Compiled via the substrate's CSharpCondition walker.")] string? condition = null,
        [Description("Optional hit-count gate, counted over the hits at which the condition holds. Fires on the Nth of them; hitMode changes that.")] int? hitCount = null,
        [Description("Optional log-message template with literal text and {expr} interpolation fragments (e.g. 'v={value} size={box.Size}'). Each fragment uses the same expression subset as condition — literals, identifiers, member access, a text's common methods, parens, NOT, comparison binops, and typed arithmetic (+ - * / %); format specifiers are NOT yet supported. Use {{ and }} for literal braces. Rendered per hit and emitted via IDebugEventSink.OnLog.")] string? logMessage = null,
        [Description("'all' (default — surface the stop) or 'none' (don't stop; intended for logpoint mode when paired with logMessage).")] string? suspend = null,
        [Description("'equals' (default): the hitCount-th alone; 'at-least': that one and every one after it; 'every': each hitCount-th, for sampling.")] string? hitMode = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_break_source", new JsonObject
        {
            ["sourceFile"] = sourceFile, ["line"] = line, ["condition"] = condition, ["hitCount"] = hitCount, ["hitMode"] = hitMode,
            ["logMessage"] = logMessage, ["suspend"] = suspend,
        }, ct);
    }

    [McpServerTool(Name = "drhook_break_function"), Description(
        "Add a function breakpoint by method name, optionally gated by a policy. Stops at method entry. " +
        "One breakpoint stands at every method the name fits, all overloads; the reply's methods say which. " +
        "A bare name is looked for in the modules with a PDB, your code; for a library's or the framework's method give its type too. " +
        "Only loaded modules are looked in, and a module loads when its code is first used. " +
        "mayBeOptimized: true in the reply says, as for drhook_break_source, that calls of a hot method can go by without a hit. " +
        "Multiple function breakpoints are supported — each call adds to the set. " +
        "Optional policy parameters mirror drhook_break_source: 'condition' (C# expression with " +
        "access to method arguments + locals at entry), 'hitCount' (fire on Nth matching call), " +
        "'logMessage' (template with {expr} interpolation rendered per hit), 'suspend' ('all' to stop, " +
        "'none' for logpoint mode). Use drhook_continue to run to the breakpoint.")]
    public async Task<string> BreakFunction(
        [Description("Method name, alone or with its type or namespace (e.g. 'Fibonacci', 'MyClass.Fibonacci' or 'MyNamespace.MyClass.Fibonacci'). A local function goes by its own name, a constructor as 'MyClass.ctor', a property's getter as 'MyClass.get_Total'.")] string functionName,
        [Description("Optional C# condition (e.g. 'n > 0'). Has access to method arguments + locals at entry. Compiled via the substrate's CSharpCondition walker.")] string? condition = null,
        [Description("Optional hit-count gate, counted over the calls at which the condition holds. Fires on the Nth of them; hitMode changes that.")] int? hitCount = null,
        [Description("Optional log-message template with {expr} interpolation (e.g. 'entered with n={n}'). Same expression subset as condition; rendered per hit and emitted via IDebugEventSink.OnLog.")] string? logMessage = null,
        [Description("'all' (default — surface the stop) or 'none' (don't stop; intended for logpoint mode when paired with logMessage).")] string? suspend = null,
        [Description("'equals' (default): the hitCount-th alone; 'at-least': that one and every one after it; 'every': each hitCount-th, for sampling.")] string? hitMode = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_break_function", new JsonObject
        {
            ["functionName"] = functionName, ["condition"] = condition, ["hitCount"] = hitCount, ["hitMode"] = hitMode,
            ["logMessage"] = logMessage, ["suspend"] = suspend,
        }, ct);
    }

    [McpServerTool(Name = "drhook_break_exception"), Description(
        "Set an exception breakpoint that stops execution when an exception of the specified type is " +
        "thrown. Without one, only an unhandled exception stops the session; a caught one never does, at any phase, " +
        "and drhook_break_clear returns the session to that. Matching is SUBCLASS-AWARE: a filter on a base type (e.g. 'System.IOException' or " +
        "'MyApp.DomainException') matches every subclass — including types defined in the target's own " +
        "module. Multiple filters compose with OR semantics; arm one per type you want covered. " +
        "Common idioms: typeName='*' phase='first-chance' = break on every throw (DAP 'all'); " +
        "typeName='*' phase='unhandled' = break only on unhandled exceptions, as with none armed (DAP 'user-unhandled'). " +
        "The optional condition is a C# expression evaluated at each matching exception; pair with " +
        "suspend='none' and logMessage for a non-stopping exception logpoint. " +
        "Returns the substrate-assigned id; pass it to drhook_break_remove to disarm, or " +
        "see drhook_break_list to inspect what's currently armed.")]
    public async Task<string> BreakException(
        [Description("Fully-qualified CLR type name (e.g. 'System.NullReferenceException', 'MyApp.DomainException'), or '*' for any type. Matching is subclass-aware via the substrate's cross-module ICorDebugType.GetBase walk — a filter on a base catches every derived throw, regardless of which module defines the derived type.")] string typeName,
        [Description("Exception phase: 'any' (default — match any phase), 'first-chance' (fired at the throw site), 'user-first-chance' (search reached first user code), 'catch-handler-found' (a handler has been resolved), or 'unhandled' (no handler found).")] string? phase = null,
        [Description("Optional C# condition gating the breakpoint. Only stops when the expression evaluates true. Has access to the in-flight exception via 'ex' (e.g. 'ex.Code == 42'). Compiled via the substrate's CSharpCondition walker.")] string? condition = null,
        [Description("Optional hit-count gate, counted over the matching exceptions at which the condition holds. Fires on the Nth of them; hitMode changes that.")] int? hitCount = null,
        [Description("Optional log-message template with {expr} interpolation (e.g. 'caught {ex.Code}'). Rendered per matching exception and emitted via IDebugEventSink.OnLog. Pair with suspend='none' for non-stopping exception telemetry.")] string? logMessage = null,
        [Description("'all' (default — surface the stop) or 'none' (don't stop; intended for logpoint-style emission when paired with logMessage).")] string? suspend = null,
        [Description("'equals' (default): the hitCount-th alone; 'at-least': that one and every one after it; 'every': each hitCount-th, for sampling.")] string? hitMode = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_break_exception", new JsonObject
        {
            ["typeName"] = typeName, ["phase"] = phase, ["condition"] = condition, ["hitCount"] = hitCount, ["hitMode"] = hitMode,
            ["logMessage"] = logMessage, ["suspend"] = suspend,
        }, ct);
    }

    [McpServerTool(Name = "drhook_break_remove"), Description(
        "Remove a breakpoint or exception filter by its substrate-assigned id, a pending source " +
        "breakpoint too. Use drhook_break_list first to discover ids. The substrate's lists say which " +
        "kind (source / function / exception) the id names. Returns status='removed', or an error " +
        "when no breakpoint has the id.")]
    public async Task<string> BreakRemove(
        [Description("Substrate-assigned breakpoint id, as returned by drhook_break_source, drhook_break_function, or drhook_break_exception, or as listed in drhook_break_list.")] int id,
        CancellationToken ct = default)
    {
        return await Session("drhook_break_remove", new JsonObject { ["id"] = id }, ct);
    }

    [McpServerTool(Name = "drhook_break_list"), Description(
        "List all breakpoints with full descriptors — source, function, exception, and pending (source breakpoints " +
        "no loaded module has bound yet). " +
        "Each entry includes: id (use with drhook_break_remove), location (file:line, with boundLine when the breakpoint " +
        "is at a later line than asked / Type.Method / typeName+phase), " +
        "hits (how many times it was hit, those its policy declined too), mayBeOptimized and withoutPlace when so (a Release build: " +
        "hits can be missing, and code was compiled that has no place for it; see drhook_break_source), and " +
        "policy (when one is attached — condition / hitCount / logMessage / suspend, as the agent originally supplied). " +
        "Use this to discover IDs and to verify what's armed before stepping.")]
    public async Task<string> BreakList(CancellationToken ct = default)
    {
        return await Session("drhook_break_list", new JsonObject(), ct);
    }

    [McpServerTool(Name = "drhook_break_clear"), Description(
        "Clear all breakpoints, or clear by category: 'source' (pending ones included), 'function', or " +
        "'exception'. Omit category, or pass 'all', to clear everything. Any other category is refused.")]
    public async Task<string> BreakClear(
        [Description("Optional category: 'source', 'function', 'exception' or 'all'. Omit to clear all.")] string? category = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_break_clear", new JsonObject { ["category"] = category }, ct);
    }

    [McpServerTool(Name = "drhook_threads"), Description(
        "Every thread at the current stop, at a Pause stop too: its id, its name, its stack with lines, and the lock it waits for with the thread that holds " +
        "it. Threads that wait for each other in a circle are told as a deadlock. This is the tool for a program that hangs: drhook_attach without a " +
        "breakpoint, then this. waitsFor names the variables that hold the awaited object; certain is false where the runtime told only who holds it, and any " +
        "of them can be it. A thread without waitsFor was not found to wait for a lock: its stack says where it is. For a program that runs, use drhook_snapshot. " +
        "To read a thread's variables, give its id and a frame, the index in its stack, to drhook_locals.")]
    public async Task<string> Threads(
        [Description("What you expect the threads to be doing (optional but valuable)")] string? hypothesis = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_threads", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_locals"), Description(
        "Inspect local variables + arguments at the current stop — names, values, types, and the target's process " +
        "metrics (working set, private bytes, thread count, with deltas; and gc, its garbage collections since the " +
        "previous reply, with waitedOnDebugger when the debugger itself held some up, and incomplete when events of them are missing). " +
        "Returns ONE level: each object/array node carries a hasChildren flag instead of being " +
        "walked deep (deep recursion faulted in the runtime's unwinder at scale, ADR-007). To look " +
        "inside a node, call drhook_expand with its name — expansion is lazy and navigable. A decimal, a date, a Guid, an enum " +
        "('Friday (5)'), a T?, a boxed value and what a ref refers to read as the value; a null as value: null. A list, a dictionary and a set have their elements as children, and with an array a count. Only the locals " +
        "in scope at the frame's position are listed. An async method, an iterator and a lambda have the variables their author wrote; those of scope " +
        "captured belong to the method around, and a lambda has the ones it uses. notAvailable marks a variable " +
        "the runtime cannot read at this point, as in optimized code (a Release build, the framework): not a null. By default " +
        "the stop's own thread and its newest frame; thread and frame choose others, as drhook_threads shows them.")]
    public async Task<string> Locals(
        [Description("What you expect the variables to show (optional but valuable)")] string? hypothesis = null,
        [Description("1 = locals/args + one level of children (default); 0 = collapsed (just the variables, each with hasChildren). Deeper levels are reached via drhook_expand, not this parameter.")] int depth = 1,
        [Description("Whose variables: a thread's id from drhook_threads. Default: the thread that stopped. Required at a Pause stop, which names none.")] int? thread = null,
        [Description("Which frame of that thread: its index in the stack, 0 the newest.")] int frame = 0,
        CancellationToken ct = default)
    {
        return await Session("drhook_locals", new JsonObject { ["hypothesis"] = hypothesis, ["depth"] = depth, ["thread"] = thread, ["frame"] = frame }, ct);
    }

    [McpServerTool(Name = "drhook_expand"), Description(
        "Lazily expand ONE level of an object or array at the current stop — the navigable replacement " +
        "for deep drhook_locals. Give the variable by the name drhook_locals shows — a local or captured name, 'this', " +
        "or an argument's parameter name (e.g. 'box') — and an " +
        "optional '/'-separated path of child node names to walk into first (field names, '[i]' for an " +
        "index, '[\"tea\"]' for a dictionary's key — exactly as drhook_locals shows them; an element past the 64 shown too). Returns that node's immediate children, each " +
        "flagged hasChildren if it can be expanded further. Bounded per call, so an arbitrarily large or " +
        "deep object graph stays fully observable without the wide eager walk that faulted at scale. " +
        "An object may have a display, its author's text for a debugger; displayNotEvaluated is that text when filling it in takes running the program's " +
        "code, which evaluateDisplay asks for. thread and frame choose whose variable it is, as in drhook_locals.")]
    public async Task<string> Expand(
        [Description("Variable to expand by the name drhook_locals shows: a local or captured name, 'this', or an argument's parameter name (e.g. 'box'). 'argN' is the frame's Nth argument as it is: in an async method and a lambda 'arg0' is the compiler's own object.")] string target,
        [Description("REQUIRED: what you expect to find at this node — state it before you look (epistemic discipline).")] string hypothesis,
        [Description("Optional '/'-separated child path to walk before expanding, e.g. '_indexes/[0]/_root'. Empty expands the variable itself.")] string path = "",
        [Description("Whose variable: a thread's id from drhook_threads. Default: the thread that stopped.")] int? thread = null,
        [Description("Which frame of that thread: its index in the stack, 0 the newest.")] int frame = 0,
        [Description("Run the program's own code to fill in this node's display, shown until then as displayNotEvaluated. Default false: looking at a variable runs none of it. The code runs on the stopped thread, for at most 10 s, and can change the program's state.")] bool evaluateDisplay = false,
        CancellationToken ct = default)
    {
        // A slash inside a dictionary's text key, ["a/b"], belongs to the key.
        string[] segments = Regex.Matches(path, """(?:"(?:[^"\\]|\\.)*"|[^/])+""").Select(m => m.Value.Trim()).Where(s => s.Length > 0).ToArray();
        return await Session("drhook_expand", new JsonObject
        {
            ["target"] = target,
            ["path"] = new JsonArray(segments.Select(p => (JsonNode?)p).ToArray()),
            ["hypothesis"] = string.IsNullOrWhiteSpace(hypothesis) ? null : hypothesis,
            ["thread"] = thread, ["frame"] = frame, ["evaluateDisplay"] = evaluateDisplay,
        }, ct);
    }

    [McpServerTool(Name = "drhook_snapshot_image"), Description(
        "Render the CURRENT debug-state as a PNG IMAGE you can SEE — the same compact view drhook-viz-console " +
        "shows (session, stop, call stack, the source-on-step pane with the stopped line marked, locals/args, " +
        "breakpoints, stream counts), rasterized through the shared renderer so the image is exactly what a view " +
        "shows. Use while stopped to PERCEIVE the state visually rather than reading JSON — and the same eye for " +
        "inspecting a Mira/TUI/GUI surface under development. Returns a short caption plus the image. Requires a " +
        "hypothesis: state what you expect the state to look like before you look.")]
    public async Task<IEnumerable<ContentBlock>> SnapshotImage(
        [Description("What you expect the state to look like. Required — state it before you look (epistemic discipline).")] string hypothesis,
        CancellationToken ct = default)
    {
        return await SessionImage("drhook_snapshot_image", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_capture_visual"), Description(
        "Capture the live GUI debuggee's OWN rendered window as a PNG you can SEE — cooperation-free, by " +
        "func-evaluating the target's framework render APIs at the current stop (nothing is added to the target). " +
        "The complement to drhook_snapshot_image: that shows the DEBUGGER's view of state (locals/stack/source); " +
        "this shows the DEBUGGEE's actual pixels — the visual half of the picture. PRECONDITION: stopped on the UI " +
        "THREAD — break at a UI-thread site (a timer tick, an event handler) and continue to it first; the render " +
        "runs on the stop's thread. For Avalonia: WPF and WinUI are not built yet. The *Type / *Module / getter params " +
        "name another type in the same chain (app-current → window getters → construct pixel-size + render-target " +
        "bitmap → render(window) → save(path)). Returns a caption with the capture trace plus the image. Requires a " +
        "hypothesis: state what you expect the window to show before you look. CHARACTERIZED LIMIT: low-risk, not " +
        "zero-risk — in 1 of 41 observed captures the app's UI thread was left hung after detach (root cause " +
        "unreproduced); if the app beachballs afterwards, sample it (`sample <pid> 3`) before killing it. GUARDED: once " +
        "a capture has run, drhook_detach (and a Borrowed drhook_stop) report uiLiveness — whether the app's UI thread " +
        "still drains its dispatcher after release. Detach from the stop to get a verdict.")]
    public async Task<IEnumerable<ContentBlock>> CaptureVisual(
        [Description("What you expect the rendered window to show. Required — state it before you look (epistemic discipline).")] string hypothesis,
        [Description("Image width in pixels (default 1024).")] int width = 1024,
        [Description("Image height in pixels (default 768).")] int height = 768,
        [Description("Module substring holding the application type (default Avalonia 'Avalonia.Controls').")] string appModule = "Avalonia.Controls",
        [Description("Application type, namespace-qualified (default 'Avalonia.Application').")] string appType = "Avalonia.Application",
        [Description("Static getter for the running app instance (default 'get_Current').")] string currentGetter = "get_Current",
        [Description("'/'-separated instance getter chain from the app to the top-level visual (default 'ApplicationLifetime/MainWindow').")] string windowGetterChain = "ApplicationLifetime/MainWindow",
        [Description("Module substring holding the graphics types (default Avalonia 'Avalonia.Base').")] string gfxModule = "Avalonia.Base",
        [Description("Pixel-size value type, namespace-qualified (default 'Avalonia.PixelSize').")] string pixelSizeType = "Avalonia.PixelSize",
        [Description("Render-target bitmap type, namespace-qualified (default 'Avalonia.Media.Imaging.RenderTargetBitmap').")] string bitmapType = "Avalonia.Media.Imaging.RenderTargetBitmap",
        [Description("Method that renders a visual into the bitmap (default 'Render').")] string renderMethod = "Render",
        [Description("Method that saves the bitmap to a file path (default 'Save').")] string saveMethod = "Save",
        CancellationToken ct = default)
    {
        return await SessionImage("drhook_capture_visual", new JsonObject
        {
            ["hypothesis"] = string.IsNullOrWhiteSpace(hypothesis) ? null : hypothesis,
            ["width"] = width, ["height"] = height,
            ["appModule"] = appModule, ["appType"] = appType, ["currentGetter"] = currentGetter,
            ["windowGetterChain"] = windowGetterChain, ["gfxModule"] = gfxModule, ["pixelSizeType"] = pixelSizeType,
            ["bitmapType"] = bitmapType, ["renderMethod"] = renderMethod, ["saveMethod"] = saveMethod,
        }, ct);
    }

    [McpServerTool(Name = "drhook_stop"), Description(
        "End the active debugging session — the normal way to finish. " +
        "Borrowed sessions (started with drhook_attach) detach and leave the target running. " +
        "Owned sessions (started with drhook_launch) detach the debugger, then ask the target to exit: SIGTERM (on Windows " +
        "CTRL+BREAK, ADR-016 6.4), which a program with a handler honours (exit 0) and one without ends on abruptly " +
        "(killed by signal 15; on Windows exit code 0xC000013A); the result says which (finding 110, ADR-016 6.2). A " +
        "target still running ~2s later is NOT killed: it is left running and reported (targetLeftRunning, pid) — end " +
        "it with drhook_kill, or let it finish. " +
        "Use drhook_detach to explicitly keep an attached target running, or drhook_kill to force-terminate. " +
        "A program that ends by itself, such as a probe or a test run, is better continued to its end: " +
        "drhook_continue until processExited. " +
        "With an evaluation held (heldEvaluation, ADR-020), ICorDebug cannot detach: an Owned target is killed, and " +
        "the result says why; a Borrowed session's stop is refused, and the session goes on (drhook_continue, or " +
        "drhook_kill). " +
        "A program that does not answer the debugger costs up to 15 s: the answer is then status: debuggerLost with cause " +
        "DetachNotAnswered, and says what becomes of it. " +
        "Requires a hypothesis — your closing read of the session.")]
    public async Task<string> Stop(
        [Description("Your closing read — what you concluded or expected at session end (e.g. 'confirmed the off-by-one at line 42').")] string hypothesis,
        CancellationToken ct = default)
    {
        return await Session("drhook_stop", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_detach"), Description(
        "Detach the debugger and LEAVE THE TARGET RUNNING — the deliberate 'disconnect, keep it alive' action. " +
        "Borrowed sessions (drhook_attach): the target keeps running un-debugged. " +
        "Owned sessions (drhook_launch): the launched target is detached cleanly and left running — it reparents " +
        "(to launchd/PPID=1 on macOS) and keeps executing un-debugged (F-010-2; breakpoints are deactivated before " +
        "Detach so it does not hang). Contrast drhook_stop, which ENDS the session (for an Owned target, an exit " +
        "request after the detach), and drhook_kill, which force-terminates. " +
        "On Windows every detach goes through mscordbi, which closes the debugger's own handle in the target twice: a handle " +
        "the target opens in the ~30-90 ms between the two closes is closed with it (finding 119). It is rare, it matters only " +
        "for a program that must keep running after the session, and DrHook cannot prevent it. " +
        "After a drhook_capture_visual the response carries " +
        "uiLiveness (alive / unresponsive / not-checked) — whether the app's UI thread still drains a queued job once " +
        "released; detach while stopped to get a verdict. " +
        "Refused while an evaluation is held (heldEvaluation, ADR-020): ICorDebug cannot detach then. drhook_continue " +
        "lets its code return; drhook_kill ends the target. " +
        "A program that does not answer the debugger costs up to 15 s: the answer is then status: debuggerLost with cause " +
        "DetachNotAnswered, and says what becomes of it. " +
        "Requires a hypothesis.")]
    public async Task<string> Detach(
        [Description("What you expect the target to do after you disconnect (e.g. 'keeps serving requests un-debugged').")] string hypothesis,
        CancellationToken ct = default)
    {
        return await Session("drhook_detach", new JsonObject { ["hypothesis"] = hypothesis }, ct);
    }

    [McpServerTool(Name = "drhook_kill"), Description(
        "Forcibly terminate the target — the ANOMALY escape hatch, NOT normal cleanup. Every invocation is worth " +
        "investigating: a well-behaved target ends via drhook_stop. " +
        "Owned and borrowed sessions alike (DebugSession.Abandon, ADR-016 6.3): the target is stopped first (a running " +
        "one is paused, ~2s bound), then killed through the OS while stopped, so no debugger request is in flight when " +
        "it dies; one that does not stop in time is killed while running, which can leave the debugger hung. The result " +
        "says which (killedWhile: stopped | running). Borrowed: a deliberate force on a program that is not DrHook's " +
        "(F-010-1). With no active session it ends a target that its session left running (targetLeftRunning), after checking " +
        "that its pid still names that process; pass pid when there is more than one. Prefer drhook_detach to disconnect " +
        "and leave it running. Requires a hypothesis recording WHY force was needed.")]
    public async Task<string> Kill(
        [Description("WHY force is needed — what state the target is stuck in (e.g. 'eternal loop, ignores SIGTERM'). Every kill records its reason — the anomaly's value.")] string hypothesis,
        [Description("Only without an active session: the pid of the target to end, one that its session left running. Omit it when there is one such target, and during a session.")] int? pid = null,
        CancellationToken ct = default)
    {
        return await Session("drhook_kill", new JsonObject { ["hypothesis"] = hypothesis, ["pid"] = pid }, ct);
    }

    // ─── Substrate diagnostics ──────────────────────────────────────────────

    [McpServerTool(Name = "drhook_drain_anomalies"), Description(
        "Drain the substrate-anomaly buffer (ADR-007 Phase 1). Returns structured evidence " +
        "of substrate-correctness invariants the engine detected but did not raise as exceptions " +
        "— e.g. late mscordbi callbacks, depth-clamped inspections, unexpected HRESULTs from " +
        "Quiesce/Detach/Terminate, worker-thread exceptions. Each anomaly carries Kind, Thread, " +
        "Operation, Observed, Expected, plus kind-specific Context. The buffer is bounded " +
        "(capacity 256, newest-last); dropped count reports records lost to capacity since " +
        "previous drain. Anomalies are NOT errors — they are the substrate's signal that " +
        "something unexpected happened, surfaced so AI consumers can decide whether to escalate.")]
    public string DrainAnomalies()
    {
        return _supervisor.DrainAnomaliesAsJson();
    }

    [McpServerTool(Name = "drhook_drain_console"), Description(
        "Drain the captured console output of a LAUNCHED debuggee — its stdout/stderr, isolated to a " +
        "DrHook-owned pipe (ADR-011 D2/D3) so it never corrupts this MCP channel. Returns chunks " +
        "(newest-last), each tagged stream='Stdout'|'Stderr' with a UTF-8 text fragment; concatenate " +
        "text in order to reconstruct the stream (chunk boundaries are arbitrary, not line-aligned). " +
        "'dropped' reports chunks lost to the bounded buffer since the previous drain. Pull this " +
        "periodically while stepping a console app to see what it printed. (Only Launched/Owned " +
        "sessions produce captured output; an Attached target owns its own console.)")]
    public string DrainConsole()
    {
        return _supervisor.DrainConsoleAsJson();
    }

    [McpServerTool(Name = "drhook_drain_log"), Description(
        "Drain logpoint output — the rendered logMessage templates from breakpoints set with " +
        "suspend='none' (non-stopping logpoints), plus any fault (isFault=true): a condition that could not be evaluated, a message that could not be rendered. " +
        "Returns records newest-last; 'dropped' reports records lost to the bounded buffer since the " +
        "previous drain. This is where a logpoint's output goes: set one with drhook_break_source " +
        "logMessage='v={value}' suspend='none', run, then drain here.")]
    public string DrainLog()
    {
        return _supervisor.DrainLogAsJson();
    }
}
