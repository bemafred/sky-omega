#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
//
// DrHook.Engine probe 120 — a target frozen from outside the debugger (ADR-016 6.7, 6.8) ===========================
//
// Question: when the target is frozen by the operating system while DrHook asks mscordbi for something only the
// target's runtime can answer, is the call held, on every platform, for as long as the target stays frozen? What ends
// it if the target is never thawed, and does a thaw release it with the debugger usable?
//
// Why: three things in ADR-016 wait on a debugger failure that can be made on demand. The lost path through a worker
// needs an induced loss, and probe 106's (probe 100's crashing target) hangs the debugger in 1 to 7 of 10 runs on Unix
// and never on Windows. drhook-mcp's 30 s debugger-work bound has no construction that holds a native call for it.
// WorkerTest's stand-in for a hung worker stops the worker itself with SIGSTOP, which Windows does not have. And no
// DebuggerError has been made on purpose (6.8). A frozen target is a candidate for all of them.
//
// What mscordbi does with a request the target does not answer (read in dotnet/runtime release/10.0, bc2f6ac):
//   - A request that needs the target's runtime is an IPC event. CordbRCEventThread::SendIPCEvent (process.cpp 9919)
//     waits for the target's acknowledgement, for the target's exit, or for CORDB_WAIT_TIMEOUT: 360,000 ms in a
//     release build (process.cpp 260; DbgWaitTimeout changes it only in a debug build, 275-290). Over the transport it
//     waits only for an event that needs a reply (RemoteEventChannel::NeedToWaitForAck); on Windows for every event
//     that is not asynchronous (LocalEventChannel::NeedToWaitForAck).
//   - On the timeout it reads the target's control block (CheckForUnrecoverableError), and, finding no error there,
//     calls UnrecoverableError with CORDBG_E_TIMEOUT (0x80131C08). That writes the error into the target's control
//     block (UpdateLeftSideDCBField) and only then sends DebuggerError (process.cpp 8491).
//   - Windows reads and writes a suspended process's memory without its help. On Linux and macOS mscordbi reads it
//     directly when it can (ShimRemoteDataTarget::ReadVirtual) and otherwise over the transport, and it always writes
//     over the transport (ShimRemoteDataTarget::WriteVirtual). A transport request waits for its reply, or for the
//     target's exit, with no timeout (DbgTransportSession::SendRequestMessageAndWait, INFINITE).
//
// Construction, one session per debugger process, as drhook-mcp gives each session a worker of its own: the child
// starts the target and attaches, pauses it, sets a breakpoint on Probe120.Beat at that stop (drhook_attach sets its
// breakpoint while the target is stopped), and runs to the breakpoint. It then freezes the
// target (Linux and macOS: SIGSTOP to the target alone; Windows: NtSuspendProcess on its handle, an ntdll export that
// Microsoft does not document) and, on a thread of its own, sets a second breakpoint, on Probe120.Mark, which is what
// drhook_break_function does at a stop, and debugger work under drhook-mcp's 30 s bound. After the hold it thaws the
// target (SIGCONT; NtResumeProcess) and waits up to 30 s for the call. A session that is not lost then clears its
// breakpoints, resumes, and lets the target end by itself (its stop file); a lost one is disposed, which makes no
// native call, and the target is watched for 10 s.
//
// Modes and hypotheses:
//   thaw (hold 40 s, past the 30 s bound and one 5 s health period): on every platform and read path the call has not
//        returned when the target is thawed, returns within 30 s after it with the breakpoint set, and the session
//        ends with the target's natural exit and no DebuggerError, since 40 s is well inside mscordbi's 360 s.
//   frozen (hold 420 s): on Windows, DebuggerError with CORDBG_E_TIMEOUT 350 to 420 s after the freeze, while the target
//        is still frozen, and the call returns before the thaw. On Linux and macOS where reads are direct, no
//        DebuggerError while the target is frozen, because at 360 s the error is written into the target over the
//        transport and the write waits for it; then DebuggerError with CORDBG_E_TIMEOUT within 30 s after the thaw.
//        Where reads go over the transport, as in thaw mode: the call held for the whole 420 s, released by the thaw
//        with the breakpoint set, no DebuggerError, and the target's natural exit. That prediction is revised from the
//        first one (DebuggerError after the thaw on every Unix path) by a trial on omega at 80a3405, where both read
//        paths go over the transport: the call was held 420 s and released 4 ms after the thaw with the breakpoint set,
//        and no DebuggerError came. Read as: the call waits in a transport request, which has no timeout, before it
//        reaches the IPC wait that has one. Where exactly it waits is not recorded.
//   Not predicted: what a lost session's target does afterwards (held, running, ended), and on Windows when the
//   debugger's process ends.
//
// Read paths (finding 101), as probes 102 and 112: on Linux a descendant is read directly and a reparented target over
// the transport; on macOS a dotnet-hosted target and one started through its ad hoc signed apphost (both over the
// transport on omega and macbook, where SIP is enabled); Windows has no transport. Each session records its path.
//
// Recorded per session: the read path; when the call began and returned, relative to the freeze; its result; when
// DebuggerError came, with its errorHR; the thaw; whether the session was lost; its end; the debugger's events and
// anomalies; and, from the parent, whether the target outlived the child. The parent bounds each child (240 s for
// thaw, 600 s for frozen, 90 s of silence) and ends it past that; then it ends a target still alive, if it is still the
// target's executable, and the record says so.
//
// N: --sessions (thaw, default 10) and --frozen-sessions (default 2) per read path. The frozen mode tests a
// prediction read from the source, at 7 minutes a session.
//
// The probe is self-contained, as each probe here is: its record must not change when another probe's code does.
//
// Output: a report on stdout; with --out <file>, the facts as JSON.
// Result codes: 0 every session as predicted; 1 otherwise, which is a finding, not a fault of the probe; 2 the probe
// could not run (bad arguments, the target build failed or left no apphost).
//
// Usage (from poc/drhook-engine):
//   dotnet run --no-cache 120-freeze-smoke.cs [--mode thaw|frozen] [--sessions N] [--frozen-sessions M] [--out facts.json]

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using SkyOmega.DrHook.Engine;

if (args.Length == 7 && args[0] == "child")
    return Child(args[1], args[2], args[3], args[4], args[5], int.Parse(args[6], CultureInfo.InvariantCulture));

int thawSessions = 10, frozenSessions = 2;
string? outFile = null;
string[] modes = ["thaw", "frozen"];
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--sessions" && i + 1 < args.Length && int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out int n) && n > 0) { thawSessions = n; i++; }
    else if (args[i] == "--frozen-sessions" && i + 1 < args.Length && int.TryParse(args[i + 1], CultureInfo.InvariantCulture, out int m) && m > 0) { frozenSessions = m; i++; }
    else if (args[i] == "--mode" && i + 1 < args.Length && args[i + 1] is "thaw" or "frozen") modes = [args[++i]];
    else if (args[i] == "--out" && i + 1 < args.Length) outFile = Path.GetFullPath(args[++i]);
    else { Console.WriteLine($"FAIL(2): unknown argument '{args[i]}'. Usage: 120-freeze-smoke.cs [--mode thaw|frozen] [--sessions N] [--frozen-sessions M] [--out facts.json]"); return 2; }
}

string runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
string host = DotnetHostOf(runtimeDirectory);
string? dll = BuildTarget(host, Path.GetFullPath("120-freeze-target.cs"));
if (dll is null) { Console.WriteLine("FAIL(2): could not build 120-freeze-target.cs"); return 2; }
string appHost = AppHostOf(dll);
if (!File.Exists(appHost)) { Console.WriteLine($"FAIL(2): the target build left no apphost at {appHost}"); return 2; }

JsonObject environment = EnvironmentFacts(host, runtimeDirectory, appHost, thawSessions, frozenSessions);
Console.WriteLine("environment:");
foreach (var (key, value) in environment) Console.WriteLine($"  {key}: {value?.ToJsonString().Trim('"')}");

(string Launcher, string Path)[] paths = OperatingSystem.IsWindows() ? [("dotnet", "child")]
    : OperatingSystem.IsMacOS() ? [("dotnet", "descendant"), ("apphost", "descendant")]
    : [("dotnet", "descendant"), ("dotnet", "reparented")];

var records = new JsonArray();
var summary = new List<string>();
bool allAsPredicted = true;
foreach (string mode in modes)
foreach (var (launcher, path) in paths)
{
    int count = mode == "thaw" ? thawSessions : frozenSessions;
    int holdSeconds = mode == "thaw" ? 40 : 420;
    var verdicts = new List<string>();
    Console.WriteLine($"{mode}, {launcher} {path}:");
    for (int k = 1; k <= count; k++)
    {
        JsonObject record = RunChild(mode, launcher, path, host, dll, appHost, holdSeconds, mode == "thaw" ? 240 : 600);
        record["sessionIndex"] = k;
        JsonNode? s = record["session"];
        string verdict;
        if (s is null || s["setup"] is not null)
            verdict = $"not run: {s?["setup"]?.GetValue<string>() ?? record["outcome"]!.GetValue<string>()}";
        else
        {
            bool returnedBeforeThaw = s["returnedBeforeThaw"]!.GetValue<bool>();
            long thawMs = s["thawMs"]!.GetValue<long>();
            long? errorMs = s["debuggerErrorMs"]?.GetValue<long>();
            string? errorHR = s["debuggerErrorHR"]?.GetValue<string>();
            long? releasedMs = s["releasedAfterThawMs"]?.GetValue<long>();
            string result = s["callResult"]?.GetValue<string>() ?? "(no result)";
            bool holds;
            if (mode == "thaw" || (!OperatingSystem.IsWindows() && s["reads"]?.GetValue<string>() == "transport"))
                holds = !returnedBeforeThaw && releasedMs is not null && result.StartsWith("id ", StringComparison.Ordinal) && result != "id 0"
                    && errorMs is null && s["naturalEnd"]?.GetValue<bool>() == true;
            else if (OperatingSystem.IsWindows())
                holds = errorMs is >= 350_000 && errorMs < thawMs && errorHR == "0x80131C08" && returnedBeforeThaw;
            else
                holds = !returnedBeforeThaw && errorMs is not null && errorMs >= thawMs && errorMs <= thawMs + 30_000 && errorHR == "0x80131C08";
            string held = returnedBeforeThaw ? $"returned at {s["callEndedMs"]} ms"
                : releasedMs is not null ? $"held to the thaw, released {releasedMs} ms after it"
                : "held to the thaw, not released within 30 s of it";
            verdict = (holds ? "as predicted" : "NOT as predicted")
                + $": reads {s["reads"]?.GetValue<string>()}, call {held}, result [{result}]"
                + $", DebuggerError {(errorMs is null ? "none" : $"{errorHR} at {errorMs} ms")}, thaw at {thawMs} ms, end: {s["end"]?.GetValue<string>()}";
            allAsPredicted &= holds;
        }
        if (verdict.StartsWith("not run", StringComparison.Ordinal)) allAsPredicted = false;
        verdicts.Add(verdict);
        Console.WriteLine($"  {k,2}: {verdict}");
        foreach (JsonNode? action in record["parentActions"]!.AsArray()) Console.WriteLine($"      parent: {action}");
        records.Add(record);
    }
    summary.Add($"  {mode,-7} {launcher + " " + path,-20} as predicted {verdicts.Count(v => v.StartsWith("as predicted", StringComparison.Ordinal))}/{count}");
}

Console.WriteLine("summary:");
foreach (string line in summary) Console.WriteLine(line);
if (outFile is not null)
{
    var report = new JsonObject { ["probe"] = "120-freeze", ["recordedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), ["environment"] = environment, ["sessions"] = records };
    File.WriteAllText(outFile, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"facts written to {outFile}");
}
Console.WriteLine(allAsPredicted
    ? "RESULT(0): every session as predicted (see the header for each mode's hypothesis)"
    : "RESULT(1): a session was not as predicted, or did not run (see above); a finding, not a fault of the probe");
return allAsPredicted ? 0 : 1;

// ---- the parent: one child, one session ---------------------------------------------------------------------------

static JsonObject RunChild(string mode, string launcher, string path, string host, string dll, string appHost, int holdSeconds, int boundSeconds)
{
    var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (string a in new[] { "child", mode, launcher, path, host, dll, holdSeconds.ToString(CultureInfo.InvariantCulture) })
        psi.ArgumentList.Add(a);
    var bound = Stopwatch.StartNew();
    using Process child = Process.Start(psi)!;
    var errors = new List<string>();
    child.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (errors) if (errors.Count < 100) errors.Add(e.Data); };
    child.BeginErrorReadLine();
    var lines = new BlockingCollection<string?>();
    var reader = new Thread(() =>
    {
        string? line;
        while ((line = child.StandardOutput.ReadLine()) is not null) lines.Add(line);
        lines.Add(null);
    }) { IsBackground = true };
    reader.Start();

    var record = new JsonObject { ["mode"] = mode, ["launcher"] = launcher, ["path"] = path };
    var parentActions = new JsonArray();
    int targetPid = 0;
    string outcome = "child-ended-without-a-session";
    string lastStage = "";
    while (true)
    {
        if (bound.Elapsed > TimeSpan.FromSeconds(boundSeconds)) { outcome = "child-past-its-bound"; parentActions.Add($"the child ran past {boundSeconds} s, at '{lastStage}'"); break; }
        if (!lines.TryTake(out string? line, TimeSpan.FromSeconds(90))) { outcome = "child-silent"; parentActions.Add($"no output from the child for 90 s after '{lastStage}'"); break; }
        if (line is null) break;
        if (line.StartsWith("child: stage=", StringComparison.Ordinal)) { lastStage = line["child: stage=".Length..]; continue; }
        if (line.StartsWith("child: target=", StringComparison.Ordinal)) { targetPid = int.Parse(line["child: target=".Length..], CultureInfo.InvariantCulture); continue; }
        if (line.StartsWith("child: session=", StringComparison.Ordinal)) { record["session"] = JsonNode.Parse(line["child: session=".Length..]); outcome = "session-recorded"; continue; }
    }

    if (!child.WaitForExit(outcome == "session-recorded" ? 10_000 : 0))
    {
        // Only the child: a call blocked inside mscordbi cannot be cancelled, and its process is the unit of recovery.
        child.Kill();
        child.WaitForExit(5000);
        parentActions.Add($"ended the child ({outcome}, at '{lastStage}')");
    }

    // A target still alive once its debugger's process is gone. On Windows a debugged process ends with its debugger
    // (findings 106, 119), so it is given 2 s for that; anywhere it may still be frozen or held at a stop.
    if (targetPid != 0)
    {
        var after = Stopwatch.StartNew();
        while (TargetAlive(targetPid) && after.Elapsed < TimeSpan.FromSeconds(2)) Thread.Sleep(50);
        record["targetAliveAfterChild"] = TargetAlive(targetPid);
        if (TargetAlive(targetPid))
        {
            string expectedName = launcher == "dotnet" ? "dotnet" : Path.GetFileNameWithoutExtension(appHost);
            try
            {
                using Process leftover = Process.GetProcessById(targetPid);
                if (leftover.ProcessName.Length > 0 && expectedName.StartsWith(leftover.ProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    leftover.Kill();
                    parentActions.Add($"target {targetPid} alive 2 s after its debugger's process ended: ended by the parent");
                }
            }
            catch (ArgumentException) { }
        }
    }

    record["outcome"] = outcome;
    record["parentActions"] = parentActions;
    if (outcome != "session-recorded")
        lock (errors) record["stderr"] = new JsonArray(errors.Select(e => (JsonNode?)e).ToArray());
    return record;
}

// ---- the child: one session ---------------------------------------------------------------------------------------

static int Child(string mode, string launcher, string path, string host, string dll, int holdSeconds)
{
    const string Module = "120-freeze-target";
    var s = new JsonObject { ["mode"] = mode, ["holdSeconds"] = holdSeconds };
    string stopFile = Path.Combine(Path.GetTempPath(), $"probe120-stop-{Environment.ProcessId}");
    File.Delete(stopFile);
    string[] command = launcher == "dotnet" ? [host, dll] : [AppHostOf(dll)];
    string? dotnetRoot = launcher == "apphost" ? DotnetRootOf(host) : null;

    Console.WriteLine("child: stage=start-target");
    (int pid, Process? waitable) = StartTarget(path, command, dotnetRoot, [stopFile]);
    Console.WriteLine($"child: target={pid}");
    s["pid"] = pid;

    var sink = new Sink();
    Console.WriteLine("child: stage=attach");
    DebugSession session;
    try { session = DebugSession.Attach(pid, sink); }
    catch (Exception e)
    {
        s["setup"] = $"attach failed: {e.GetType().Name}: {e.Message}";
        Console.WriteLine($"child: session={s.ToJsonString()}");
        return 0;
    }
    s["reads"] = MemoryOpen(pid)["reads"]!.GetValue<string>();

    // A breakpoint is set while the target is stopped, as drhook_attach does: it pauses a target that does not stop by
    // itself (EngineSteppingSession). Set on the running target, it was not set in 4 of 10 sessions on omega-windows.
    Console.WriteLine("child: stage=first-stop");
    session.Pause();
    StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(10));
    int beat = paused is not null ? session.SetBreakpoint(Module, "Probe120", "Beat") : 0;
    StopInfo? first = null;
    if (beat > 0)
    {
        session.Resume();
        first = session.WaitForStop(TimeSpan.FromSeconds(30));
    }
    if (first?.Reason != StopReason.Breakpoint)
    {
        s["setup"] = paused is null ? "no stop within 10 s of the Pause"
            : beat == 0 ? $"the breakpoint on Probe120.Beat was not set at the {paused.Reason} stop"
            : $"no Breakpoint stop within 30 s (got {first?.Reason.ToString() ?? "none"})";
        session.Dispose();
        File.WriteAllText(stopFile, "stop");
        Console.WriteLine($"child: session={s.ToJsonString()}");
        return 0;
    }

    // The freeze, then the call, on a thread of its own: a call blocked in mscordbi cannot be cancelled.
    Console.WriteLine("child: stage=freeze");
    long frozenAt = Stopwatch.GetTimestamp();
    string? freezeError = null;
    if (OperatingSystem.IsWindows())
    {
        int status = NtSuspendProcess(waitable!.Handle);
        if (status != 0) freezeError = $"NtSuspendProcess 0x{status:X8}";
    }
    else if (kill(pid, OperatingSystem.IsMacOS() ? 17 : 19) != 0) // SIGSTOP: 17 on macOS, 19 on Linux
        freezeError = $"kill(SIGSTOP) errno {Marshal.GetLastPInvokeError()}";
    s["freeze"] = OperatingSystem.IsWindows() ? "NtSuspendProcess" : "SIGSTOP";
    if (freezeError is not null)
    {
        s["setup"] = $"the freeze failed: {freezeError}";
        session.Dispose();
        File.WriteAllText(stopFile, "stop");
        Console.WriteLine($"child: session={s.ToJsonString()}");
        return 0;
    }

    var call = new CallRecord();
    var thread = new Thread(() =>
    {
        call.StartedMs = (long)Stopwatch.GetElapsedTime(frozenAt).TotalMilliseconds;
        string result;
        try { result = $"id {session.SetBreakpoint(Module, "Probe120", "Mark")}"; }
        catch (Exception e) { result = $"{e.GetType().Name}: {e.Message}"; }
        call.Result = result;
        call.EndedMs = (long)Stopwatch.GetElapsedTime(frozenAt).TotalMilliseconds;
        call.Done.Set();
    }) { IsBackground = true, Name = "probe120-call" };
    thread.Start();

    Console.WriteLine("child: stage=hold");
    long nextLine = 15_000;
    while (Stopwatch.GetElapsedTime(frozenAt) < TimeSpan.FromSeconds(holdSeconds))
    {
        Thread.Sleep(250);
        long ms = (long)Stopwatch.GetElapsedTime(frozenAt).TotalMilliseconds;
        if (ms >= nextLine) { Console.WriteLine($"child: stage=hold {ms / 1000} s, call {(call.Done.IsSet ? "returned" : "held")}"); nextLine += 15_000; }
    }
    bool returnedBeforeThaw = call.Done.IsSet;

    Console.WriteLine("child: stage=thaw");
    long thawMs = (long)Stopwatch.GetElapsedTime(frozenAt).TotalMilliseconds;
    string? thawError = null;
    if (OperatingSystem.IsWindows())
    {
        int status = NtResumeProcess(waitable!.Handle);
        if (status != 0) thawError = $"NtResumeProcess 0x{status:X8}";
    }
    else if (kill(pid, OperatingSystem.IsMacOS() ? 19 : 18) != 0) // SIGCONT: 19 on macOS, 18 on Linux
        thawError = $"kill(SIGCONT) errno {Marshal.GetLastPInvokeError()}";
    bool released = returnedBeforeThaw || call.Done.Wait(TimeSpan.FromSeconds(30));

    s["callStartedMs"] = call.StartedMs;
    s["returnedBeforeThaw"] = returnedBeforeThaw;
    s["callEndedMs"] = released ? call.EndedMs : null;
    s["callResult"] = released ? call.Result : null;
    s["thawMs"] = thawMs;
    s["thawError"] = thawError;
    s["releasedAfterThawMs"] = released && !returnedBeforeThaw ? call.EndedMs - thawMs : null;
    if (sink.DebuggerErrorAt is { } errorAt)
    {
        s["debuggerErrorMs"] = (long)Stopwatch.GetElapsedTime(frozenAt, errorAt).TotalMilliseconds;
        s["debuggerErrorHR"] = sink.DebuggerErrorHR;
    }
    s["lost"] = session.IsDebuggerLost;

    // The end.
    if (!released)
    {
        // The call is still inside mscordbi: nothing else is asked of the session. The parent ends the target.
        s["end"] = "call-not-released";
    }
    else if (session.IsDebuggerLost)
    {
        Console.WriteLine("child: stage=dispose-lost");
        session.Dispose(); // after a loss Dispose makes no native call
        File.WriteAllText(stopFile, "stop");
        var watch = Stopwatch.StartNew();
        bool ended = false;
        while (watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (waitable is not null ? waitable.HasExited : !TargetAlive(pid)) { ended = true; break; }
            Thread.Sleep(50);
        }
        s["end"] = ended ? "lost, then the target ended" : "lost, the target alive 10 s later";
    }
    else
    {
        Console.WriteLine("child: stage=natural-end");
        session.ClearBreakpoints();
        File.WriteAllText(stopFile, "stop");
        session.Resume();
        var exitWait = Stopwatch.StartNew();
        var otherStops = new JsonArray();
        bool exitSeen = false;
        while (exitWait.Elapsed < TimeSpan.FromSeconds(30))
        {
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(30) - exitWait.Elapsed);
            if (stop is null) break;
            if (stop.Reason == StopReason.ProcessExited) { exitSeen = true; break; }
            otherStops.Add(stop.Reason.ToString());
            session.Resume();
        }
        session.Dispose();
        s["otherStops"] = otherStops;
        s["naturalEnd"] = exitSeen;
        s["end"] = exitSeen ? "the target's natural exit" : "no exit within 30 s";
    }
    s["events"] = sink.Histogram();
    s["anomalies"] = sink.Anomalies();
    File.Delete(stopFile);
    Console.WriteLine($"child: session={s.ToJsonString()}");
    return 0;
}

// Descendant: bash starts the target and waits for it, so it is bash's child and this process's grandchild (finding
// 87); bash's exit status is then the target's. Reparented: bash starts it and exits at once, so it is handed to init or
// the nearest subreaper. For the apphost, DOTNET_ROOT points it at the probe's own runtime, so the debugger never mixes
// runtime versions (finding 86). Windows: a direct child, whose first line shows its runtime is up (on Unix the attach
// itself waits for the target's debugger thread, finding 99); its stdin is closed, and it prints only that line.
static (int Pid, Process? Waitable) StartTarget(string path, string[] command, string? dotnetRoot, string[] targetArgs)
{
    string[] arguments = command.Skip(1).Concat(targetArgs).ToArray();
    if (OperatingSystem.IsWindows())
    {
        var start = new ProcessStartInfo(command[0]) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        if (dotnetRoot is not null) start.Environment["DOTNET_ROOT"] = dotnetRoot;
        Process target = Process.Start(start)!;
        target.StandardInput.Close();
        target.StandardOutput.ReadLine();
        return (target.Id, target);
    }
    var psi = new ProcessStartInfo("bash") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    psi.ArgumentList.Add("-c");
    psi.ArgumentList.Add(path == "descendant"
        ? "\"$0\" \"$@\" >/dev/null 2>&1 </dev/null & echo $!; wait $!"
        : "\"$0\" \"$@\" >/dev/null 2>&1 </dev/null & echo $!");
    psi.ArgumentList.Add(command[0]);
    foreach (string a in arguments) psi.ArgumentList.Add(a);
    if (dotnetRoot is not null) psi.Environment["DOTNET_ROOT"] = dotnetRoot;
    Process shell = Process.Start(psi)!;
    int pid = int.Parse(shell.StandardOutput.ReadLine()!.Trim(), CultureInfo.InvariantCulture);
    if (path == "reparented") shell.WaitForExit();
    return (pid, path == "descendant" ? shell : null);
}

// ---- the facts ----------------------------------------------------------------------------------------------------

// The call mscordbi makes when it attaches (PAL_OpenProcessMemory), from the same process; what it opens is released.
static JsonObject MemoryOpen(int pid)
{
    if (OperatingSystem.IsWindows()) return new JsonObject { ["call"] = "none", ["reads"] = "direct" }; // no transport
    if (OperatingSystem.IsMacOS())
    {
        uint self = MachTaskSelf();
        int kr = task_for_pid(self, pid, out uint port);
        if (kr == 0) mach_port_deallocate(self, port);
        return new JsonObject { ["call"] = "task_for_pid", ["kern_return"] = kr, ["reads"] = kr == 0 ? "direct" : "transport" };
    }
    int fd = open($"/proc/{pid}/mem", 0);
    int errno = fd == -1 ? Marshal.GetLastPInvokeError() : 0;
    if (fd != -1) close(fd);
    return new JsonObject { ["call"] = "open(/proc/<pid>/mem, O_RDONLY)", ["errno"] = errno, ["reads"] = fd != -1 ? "direct" : "transport" };
}

static bool TargetAlive(int pid)
{
    if (!OperatingSystem.IsWindows()) return kill(pid, 0) == 0 || Marshal.GetLastPInvokeError() != 3; // 3 = ESRCH
    try { using Process p = Process.GetProcessById(pid); return !p.HasExited; }
    catch (ArgumentException) { return false; }
}

// ---- the environment, recorded once by the parent -----------------------------------------------------------------

static JsonObject EnvironmentFacts(string host, string runtimeDirectory, string appHost, int thawSessions, int frozenSessions)
{
    var e = new JsonObject
    {
        ["machine"] = Environment.MachineName,
        ["os"] = RuntimeInformation.OSDescription,
        ["architecture"] = RuntimeInformation.OSArchitecture.ToString(),
        ["cores"] = Environment.ProcessorCount,
        ["probeRuntime"] = RuntimeInformation.FrameworkDescription,
        ["runtimeDirectory"] = runtimeDirectory,
        ["dotnetHost"] = host,
        ["debuggerExecutable"] = Environment.ProcessPath, // the children, which attach, run this same file
        ["targetAppHost"] = appHost,
        ["thawSessionsPerPath"] = thawSessions,
        ["frozenSessionsPerPath"] = frozenSessions,
        ["tempDirectory"] = Path.GetTempPath(),
        ["commit"] = Run("git", "rev-parse", "HEAD").Trim(),
        ["ci"] = string.Join(' ', new[] { "GITHUB_ACTIONS", "RUNNER_OS", "RUNNER_ARCH", "ImageOS", "ImageVersion" }
            .Select(v => (v, Environment.GetEnvironmentVariable(v))).Where(p => p.Item2 is not null).Select(p => $"{p.v}={p.Item2}")),
    };
    if (OperatingSystem.IsMacOS())
    {
        e["macOS"] = Run("sw_vers", "-productVersion").Trim();
        e["systemIntegrityProtection"] = Run("csrutil", "status").Trim();
    }
    if (OperatingSystem.IsLinux())
    {
        e["kernel"] = Run("uname", "-r").Trim();
        e["distribution"] = File.Exists("/etc/os-release") ? File.ReadAllLines("/etc/os-release").FirstOrDefault(l => l.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) : null;
        e["ptraceScope"] = File.Exists("/proc/sys/kernel/yama/ptrace_scope") ? File.ReadAllText("/proc/sys/kernel/yama/ptrace_scope").Trim() : "no Yama";
    }
    return e;
}

// ---- support ------------------------------------------------------------------------------------------------------

// The dotnet that runs this probe: <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>/dotnet.
static string DotnetHostOf(string runtimeDirectory)
{
    string root = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."));
    string candidate = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    return File.Exists(candidate) ? candidate : "dotnet";
}

// The dotnet root the host lives in, or null when the host was not found by path.
static string? DotnetRootOf(string host) => Path.IsPathRooted(host) ? Path.GetDirectoryName(host) : null;

// The SDK puts a program's apphost beside its dll: the same name without .dll.
static string AppHostOf(string dll) => Path.ChangeExtension(dll, OperatingSystem.IsWindows() ? ".exe" : null);

// A read-only command, bounded at 10 s; its output, or the reason there is none.
static string Run(string file, params string[] arguments)
{
    try
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in arguments) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(10_000)) { p.Kill(); return "(no answer in 10 s)"; }
        return stdout.Result.Length > 0 ? stdout.Result : stderr.Result;
    }
    catch (Exception e) { return $"(not run: {e.GetType().Name}: {e.Message})"; }
}

// The build's own dll, by name: the first "-> .dll" line of a build can be a reference's (probe 119 traced, 6e4b0c3).
static string? BuildTarget(string host, string csPath)
{
    var psi = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (string a in new[] { "build", csPath, "-c", "Debug" }) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    string output = p.StandardOutput.ReadToEnd();
    p.WaitForExit();
    if (p.ExitCode != 0) { Console.Error.WriteLine(output); return null; }
    string dllName = Path.GetFileNameWithoutExtension(csPath) + ".dll";
    foreach (var line in output.Split('\n'))
    {
        int arrow = line.IndexOf("-> ", StringComparison.Ordinal);
        if (arrow < 0) continue;
        string path = line[(arrow + 3)..].Trim();
        if (Path.GetFileName(path).Equals(dllName, StringComparison.OrdinalIgnoreCase) && File.Exists(path)) return path;
    }
    return null;
}

static uint MachTaskSelf()
{
    IntPtr libSystem = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
    return (uint)Marshal.ReadInt32(NativeLibrary.GetExport(libSystem, "mach_task_self_"));
}

[DllImport("/usr/lib/libSystem.B.dylib")] static extern int task_for_pid(uint targetTport, int pid, out uint task);
[DllImport("/usr/lib/libSystem.B.dylib")] static extern int mach_port_deallocate(uint task, uint name);
[DllImport("libc", SetLastError = true)] static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
[DllImport("libc")] static extern int close(int fd);
[DllImport("libc", SetLastError = true)] static extern int kill(int pid, int sig);

// Windows only: ntdll exports, not documented by Microsoft; each returns an NTSTATUS, 0 for success.
[DllImport("ntdll")] static extern int NtSuspendProcess(IntPtr processHandle);
[DllImport("ntdll")] static extern int NtResumeProcess(IntPtr processHandle);

// The held call's facts, written by its own thread and read after Done is set (or, for StartedMs, after the hold).
sealed class CallRecord
{
    public readonly ManualResetEventSlim Done = new(false);
    public long StartedMs = -1;
    public long EndedMs = -1;
    public string? Result;
}

// Counts the debugger's events, keeps its anomalies, and keeps when the first DebuggerError came; nothing here acts on
// the target.
sealed class Sink : IDebugEventSink
{
    private readonly Dictionary<string, int> _events = new();
    private readonly List<string> _anomalies = new();
    private long? _debuggerErrorAt;
    private string? _debuggerErrorHR;
    public void OnEvent(string name) { lock (_events) _events[name] = _events.GetValueOrDefault(name) + 1; }
    public void OnAnomaly(EngineAnomaly a)
    {
        string context = a.Context is { Count: > 0 } c ? " (" + string.Join(", ", c.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}")) + ")" : "";
        lock (_anomalies)
        {
            _anomalies.Add($"{a.Kind} in {a.Operation}: {a.Observed}{context}");
            if (a.Kind == AnomalyKind.DebuggerError && _debuggerErrorAt is null)
            {
                _debuggerErrorAt = Stopwatch.GetTimestamp();
                _debuggerErrorHR = a.Context?.GetValueOrDefault("errorHR");
            }
        }
    }
    public long? DebuggerErrorAt { get { lock (_anomalies) return _debuggerErrorAt; } }
    public string? DebuggerErrorHR { get { lock (_anomalies) return _debuggerErrorHR; } }
    public JsonObject Histogram() { lock (_events) return new JsonObject(_events.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))); }
    public JsonArray Anomalies() { lock (_anomalies) return new JsonArray(_anomalies.Select(a => (JsonNode?)a).ToArray()); }
}
