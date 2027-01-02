// Layer 1 — INTEGRATION TEST: a target that has ended is told as ended, whichever tool asks, and nothing is asked of ICorDebug
// for it.
//
// Seen live on 2026-12-23 (finding 140). A target ended while it ran watched, after a drhook_continue that did not wait: then
// drhook_locals answered "0 variables", drhook_launch was refused as "already active", and drhook_break_source crashed the
// debugger worker, in CordbProcess::EnumerateAppDomains on a process object mscordbi had given up, so that how the target
// ended was never told. A target killed from outside while it stood at a breakpoint gave a bare null reference and the
// same crash. The session guarded its calls once the debugger was lost, and not once the target had ended. The operating
// system says whether it has: every operation asks it, the end stays told, and the worker gives it as the next tool's answer.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class EndedTargetTest
{
    [TestMethod]
    public void AfterTheTargetsExit_TheEndStaysTold_AndEveryOperationIsRefused()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int exit = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// EXIT_HERE", StringComparison.Ordinal)) + 1;
        var anomalies = new BoundedAnomalySink(64);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "exit-with", "3" },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, exit);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint at EXIT_HERE is hit.");
            Assert.IsNull(session.End, "The target is at a stop: the session goes on.");
            session.Resume();
            // No end was told within 20 s once on GitHub's Windows arm64 runner (2027-01-02), and the test said no more than that. A thread left where there is
            // no instruction keeps the target from ending (finding 180); for any other cause the failure says whether the target has ended, and where its threads stand.
            StopInfo? end = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
            if (end?.ThreadAtNoInstruction is { } atTheEnd) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {atTheEnd.Says}");
            if (end is null)
            {
                string target;
                try
                {
                    session.Pause();
                    // One look can come between two of the thread's exceptions, so a target that does not halt for the pause either is looked at once more.
                    StopInfo? paused = session.WaitForStop(TimeSpan.FromSeconds(20)) ?? session.LookForAThreadAtNoInstruction();
                    if (paused?.ThreadAtNoInstruction is { } afterThePause) Assert.Inconclusive($"{KnownCause.Words} (finding 180): the target can neither halt nor end. {afterThePause.Says}");
                    target = paused is { Reason: StopReason.Pause }
                        ? $"It halted for a pause: {string.Join(" || ", session.GetThreads().Threads.Select(t => $"{t.Id} {t.Name}: {string.Join(" < ", t.Frames.Take(6).Select(f => f.Display))}"))}"
                        : $"A pause gave {paused?.Reason.ToString() ?? "no stop in 20 s, and no thread was read at no instruction"} {paused?.Detail}";
                }
                catch (TargetEndedException told) { target = $"The target had ended, and its end was not told: {told.Message}"; }
                Assert.Fail($"No end was told within 20 s of the resume from EXIT_HERE. {target}. Anomalies: {string.Join("; ", anomalies.Peek().Anomalies.Select(a => $"{a.Kind} at {a.Operation}: {a.Observed}"))}");
            }
            Assert.AreEqual(StopReason.ProcessExited, end.Reason, $"The target exits. {end.Detail}");

            var asked = Stopwatch.StartNew();
            Assert.AreEqual(StopReason.ProcessExited, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The end stays told: nothing else can come.");
            Assert.IsTrue(asked.Elapsed < TimeSpan.FromSeconds(1), $"It is told at once, not after a wait: {asked.Elapsed.TotalSeconds:F1} s.");
            Assert.AreEqual(StopReason.ProcessExited, session.End?.Reason, "The session has ended with its target.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.SetBreakpointAtLine(source, exit), "A breakpoint in a target that has ended.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.ClearBreakpoints(), "The breakpoints of a target that has ended.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.GetStackFrames(), "The stack of a target that has ended.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.GetLocals(), "The locals of a target that has ended.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.Resume(), "A resume of a target that has ended.");
        }
        finally { session.Dispose(); }
        TargetExit? ended = session.TargetExitWithin(TimeSpan.FromSeconds(5));
        // On Unix the debugger library has a reaper of its own, which may collect the exit status before DrHook's wait reads it (finding 87). DrHook cannot
        // remove it, and says so: then how the target ended is not known, and there is nothing to compare.
        if (ended is { Kind: TargetExitKind.Unknown, WhyUnknown: TargetExit.CollectedByAnotherReaper }) Assert.Inconclusive($"{KnownCause.Words} (finding 87): the target {ended.Description}.");
        Assert.AreEqual(3, ended?.Code, $"The exit code is the target's. The target {ended?.Description ?? "has no end that was read within 5 s"}.");
    }

    [TestMethod]
    public void ATargetKilledWhileItIsAtAStop_HasEnded_AndEveryOperationIsRefused()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        var anomalies = new BoundedAnomalySink(64);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookSnapshotTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, marker);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The breakpoint is hit.");

            using (Process target = Process.GetProcessById(session.ProcessId)) target.Kill();
            var killed = Stopwatch.StartNew();
            while (!session.TargetHasExited && killed.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(10); // time: asks again
            Assert.IsTrue(session.TargetHasExited, "The target was killed.");

            Assert.AreEqual(StopReason.ProcessExited, session.End?.Reason, "The target ended at the stop, and the session with it.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.GetLocals(), "The locals of a killed target.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.SetBreakpointAtLine(source, marker), "A breakpoint in a killed target.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.StepOver(), "A step in a killed target.");
            Assert.ThrowsExactly<TargetEndedException>(() => session.Resume(), "A resume of a killed target.");
        }
        finally { session.Dispose(); }
        TargetExit? exit = session.TargetExitWithin(TimeSpan.FromSeconds(5));
        // On Unix the debugger library has a reaper of its own, which may collect the exit status before DrHook's wait reads it (finding 87). DrHook cannot
        // remove it, and says so: then how the target ended is not known, and there is nothing to compare.
        if (exit is { Kind: TargetExitKind.Unknown, WhyUnknown: TargetExit.CollectedByAnotherReaper }) Assert.Inconclusive($"{KnownCause.Words} (finding 87): the target {exit.Description}.");
        if (OperatingSystem.IsWindows()) Assert.AreEqual(-1, exit?.Code, $"Process.Kill ends a process with exit code -1 on Windows. The target {exit?.Description ?? "has no end that was read within 5 s"}.");
        else Assert.AreEqual(9, exit?.Signal, $"The target was killed by SIGKILL. The target {exit?.Description ?? "has no end that was read within 5 s"}.");
        Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "A target that ends is no anomaly.");
    }

    [TestMethod]
    public void AConditionWhoseGetterEndsTheTarget_IsTheTargetsEnd_AndSaysWhichGetter()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        int use = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll() },
            workingDirectory: null, sink: new BoundedAnomalySink(64), entryModule: "DrHookFlawedTarget");
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            session.SetBreakpointAtLine(source, use, session.Compile(new BreakpointPolicySpec(Condition: "holder.Ends == 1", Suspend: SuspendPolicy.All)));
            session.Resume();

            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(40));

            Assert.AreEqual(StopReason.ProcessExited, stop?.Reason, $"The getter ends the target, and the session with it. {stop?.Detail}");
            StringAssert.Contains(stop!.Detail, "holder.Ends", "The end says which getter was evaluated.");
            StringAssert.Contains(stop.Detail, "the target ended while it was evaluated", "The end says that it came in the evaluation.");
        }
        finally { session.Dispose(); }
        TargetExit? ended = session.TargetExitWithin(TimeSpan.FromSeconds(5));
        // On Unix the debugger library has a reaper of its own, which may collect the exit status before DrHook's wait reads it (finding 87). DrHook cannot
        // remove it, and says so: then how the target ended is not known, and there is nothing to compare.
        if (ended is { Kind: TargetExitKind.Unknown, WhyUnknown: TargetExit.CollectedByAnotherReaper }) Assert.Inconclusive($"{KnownCause.Words} (finding 87): the target {ended.Description}.");
        Assert.AreEqual(5, ended?.Code, $"The exit code is the getter's. The target {ended?.Description ?? "has no end that was read within 5 s"}.");
    }

    // The worker's answers, through drhook-mcp's supervisor, as the tools give them: the end is the answer of the next tool,
    // whichever that is, with how the target ended; the tool does nothing; the worker is not lost; and the launch after it works.
    [TestMethod]
    [DataRow("drhook_launch", false)]
    [DataRow("drhook_locals", false)]
    [DataRow("drhook_threads", false)]
    [DataRow("drhook_break_source", false)]
    [DataRow("drhook_break_list", false)]
    [DataRow("drhook_snapshot_image", false)]
    [DataRow("drhook_continue", false)]
    [DataRow("drhook_step_over", false)]
    [DataRow("drhook_stop", false)]
    [DataRow("drhook_detach", false)]
    [DataRow("drhook_launch", true)]
    [DataRow("drhook_locals", true)]
    [DataRow("drhook_threads", true)]
    [DataRow("drhook_break_source", true)]
    [DataRow("drhook_continue", true)]
    [DataRow("drhook_step_over", true)]
    [DataRow("drhook_stop", true)]
    public async Task TheNextTool_TellsHowTheTargetEnded(string tool, bool killedAtAStop)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int exit = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// EXIT_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-ended-target-journal-{Guid.NewGuid():N}.ndjson");
        JsonObject Launch() => new()
        {
            ["program"] = IntegrationTargetPaths.DotnetHost(),
            ["args"] = new JsonArray("exec", IntegrationTargetPaths.SnapshotTargetDll(), "exit-with", "3"),
            ["cwd"] = null, ["sourceFile"] = source, ["line"] = exit, ["hypothesis"] = "stops at the exit", ["env"] = null,
        };
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        try
        {
            string launch = (await supervisor.CallAsync("drhook_launch", Launch(), CancellationToken.None)).Result!;
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            int pid = (int)JsonNode.Parse(launch)!["pid"]!;
            using Process target = Process.GetProcessById(pid);
            long? start = OperatingSystem.IsWindows() ? null : ProcessLifetime.StartOf(pid);
            if (killedAtAStop) target.Kill();
            else
                await supervisor.CallAsync("drhook_continue", new JsonObject { ["hypothesis"] = "it exits", ["waitForBreakpoint"] = false }, CancellationToken.None);
            // Its end as DrHook sees it. One second was not enough on a loaded macOS runner (CI 51977192243): the target still ran, and the continue
            // rightly waited for its end instead of doing nothing.
            var waited = Stopwatch.StartNew();
            while (!(start is long since ? ProcessLifetime.HasEnded(pid, since) == true : target.HasExited))
            {
                Assert.IsTrue(waited.Elapsed < TimeSpan.FromSeconds(120), "The target ends.");
                await Task.Delay(20); // time: asks again
            }

            JsonObject args = tool switch
            {
                "drhook_launch" => Launch(),
                "drhook_break_source" => new JsonObject { ["sourceFile"] = source, ["line"] = exit },
                "drhook_continue" => new JsonObject { ["hypothesis"] = "asked of an ended target", ["waitForBreakpoint"] = true },
                "drhook_locals" => new JsonObject { ["hypothesis"] = "asked of an ended target", ["depth"] = 0 },
                "drhook_break_list" => new JsonObject(),
                _ => new JsonObject { ["hypothesis"] = "asked of an ended target" },
            };
            string answer = (await supervisor.CallAsync(tool, args, CancellationToken.None)).Result!;

            StringAssert.Contains(answer, "\"stoppedReason\": \"processExited\"", $"{tool} tells the end: {answer}");
            // On Linux mscordbi's PAL may collect the exit status before DrHook's own wait reads it (1 of about 270 on omega-ubuntu, 2026-12-26);
            // DrHook then says so.
            if (!OperatingSystem.IsLinux() || !answer.Contains(TargetExit.CollectedByAnotherReaper, StringComparison.Ordinal))
                StringAssert.Contains(answer, !killedAtAStop ? "\"code\": 3" : OperatingSystem.IsWindows() ? "\"code\": -1" : "\"signal\": 9", $"{tool} tells how: {answer}");
            StringAssert.Contains(answer, "did nothing", $"{tool} says that it did nothing: {answer}");
            Assert.IsNull(supervisor.SessionWorkerPid, "The session ended with its target: no worker is in session.");
            string anomalies = supervisor.DrainAnomaliesAsJson();
            Assert.AreEqual(0, JsonNode.Parse(anomalies)!["anomalies"]!.AsArray().Count(a => (string?)a!["kind"] != "LaunchRepeated"), $"No worker was lost, and a target that ends is no anomaly: {anomalies}");

            string again = (await supervisor.CallAsync("drhook_launch", Launch(), CancellationToken.None)).Result!;
            StringAssert.Contains(again, "\"stoppedReason\": \"breakpoint\"", $"The next launch works: {again}");
        }
        finally
        {
            await supervisor.CallAsync("drhook_stop", new JsonObject { ["hypothesis"] = "the session ends" }, CancellationToken.None);
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
