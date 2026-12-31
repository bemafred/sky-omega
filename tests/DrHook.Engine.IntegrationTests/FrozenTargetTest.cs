// Layer 1 — INTEGRATION TEST: a session whose target does not answer the debugger ends, and says what became of the target.
//
// A detach asks the target to stop and to let go, and mscordbi waits for each answer without a bound. Something that holds the whole process
// keeps it from answering: here the test freezes it. So does a launch that lost a message on its way (finding 125, about one in 1,200 on
// omega-ubuntu), which no test can bring about. Until 2026-12-23 DebugSession.Dispose waited for ever then, and drhook-mcp
// discarded the worker after 30 s with no word of the cause.
//
// Through drhook-mcp's supervisor, so that the debugger that is lost is a worker's and not this process's.

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class FrozenTargetTest
{
    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(nint process);

    [TestMethod]
    public async Task StoppingALaunchedTargetThatIsFrozen_EndsIt_AndSaysWhy_AndTheNextSessionWorks()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-frozen-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, marker, "stops at the beat");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
            using Process target = Process.GetProcessById(pid);
            if (OperatingSystem.IsWindows()) Assert.AreEqual(0, NtSuspendProcess(target.Handle), "The target is frozen.");
            else using (Process freeze = Process.Start("kill", $"-STOP {pid}")) freeze.WaitForExit();

            var clock = Stopwatch.StartNew();
            string stopped = await tools.Stop("it cannot answer");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(29), $"The session's end is the engine's, before drhook-mcp discards the worker at 30 s; it took {clock.Elapsed}: {stopped}");
            JsonElement answer = JsonDocument.Parse(stopped).RootElement;
            Assert.AreEqual("debuggerLost", answer.GetProperty("status").GetString(), $"stop: {stopped}");
            Assert.AreEqual("DetachNotAnswered", answer.GetProperty("cause").GetString(), $"stop: {stopped}");
            StringAssert.Contains(answer.GetProperty("disposition").GetString(), "did not answer the debugger's requests to detach within 15 s", $"stop: {stopped}");
            Assert.IsTrue(target.WaitForExit(5000), "DrHook launched it, so DrHook ends it.");
            StringAssert.Contains(supervisor.DrainAnomaliesAsJson(), "\"DetachNotAnswered\"", "The record is kept.");

            string again = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, marker, "stops at the beat");
            StringAssert.Contains(again, "\"stoppedReason\": \"breakpoint\"", $"The next session works: {again}");
            await tools.Stop("done");
        }
        finally
        {
            if (pid != 0) try { Process.GetProcessById(pid).Kill(); } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* it has ended */ }
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }

    // ADR-023: an evaluation that has not ended alone in 200 ms has its target halted, so that the other threads can run. Here the evaluated getter holds its
    // whole process, as the freeze above does from outside, and the target does not halt. Until 2026-12-31 the session went on after 5 s and asked .NET to abort
    // the evaluation, a request that waited behind the halt for ever (Build and test 52989088502 and probe 183 on GitHub's Windows arm64 runner, where a target
    // did not halt and what held it is not known). The target cannot be frozen from outside before the evaluation: the request that starts it waits then.
    [TestMethod]
    public async Task ATargetThatDoesNotHaltWhileABreakpointsConditionIsEvaluated_EndsTheSession_AndSaysWhy_AndTheNextSessionWorks()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int begins = Array.FindIndex(lines, l => l.Contains("// MAIN_BEGINS_HERE", StringComparison.Ordinal)) + 1;
        int lap = Array.FindIndex(lines, l => l.Contains("// LAP_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-frozen-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.FlawedTargetDll(), "laps", "2", "400", "main-waits" }, source, begins, "stops before the threads' laps are counted");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
            using Process target = Process.GetProcessById(pid);
            string set = await tools.BreakSource(source, lap, "work.Freezes == 1");
            StringAssert.Contains(set, "\"id\"", $"The breakpoint is set: {set}");

            var clock = Stopwatch.StartNew();
            string continued = await tools.Continue("the target does not halt, and the session says so");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(29), $"The session's end is the engine's, before drhook-mcp discards the worker at 30 s; it took {clock.Elapsed}: {continued}");
            JsonElement answer = JsonDocument.Parse(continued).RootElement;
            Assert.AreEqual("debuggerLost", answer.GetProperty("stoppedReason").GetString(), $"continue: {continued}");
            Assert.AreEqual(15000, answer.GetProperty("haltNotAnswered").GetProperty("boundMs").GetInt32(), $"continue: {continued}");
            StringAssert.Contains(answer.GetProperty("evaluation").GetString(), "work.Freezes: the debugger lost the target while it was evaluated. It did not halt within 15 s when DrHook asked it to", $"continue: {continued}");
            StringAssert.Contains(answer.GetProperty("prompt").GetString(), "DrHook launched the target, so it is ended through the operating system", $"continue: {continued}");
            Assert.IsTrue(target.WaitForExit(5000), "DrHook launched it, so DrHook ends it.");
            StringAssert.Contains(supervisor.DrainAnomaliesAsJson(), "\"HaltNotAnswered\"", "The record is kept.");

            string again = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.FlawedTargetDll(), "laps", "2", "400", "main-waits" }, source, begins, "stops before the threads' laps are counted");
            StringAssert.Contains(again, "\"stoppedReason\": \"breakpoint\"", $"The next session works: {again}");
            await tools.Stop("done");
        }
        finally
        {
            if (pid != 0) try { Process.GetProcessById(pid).Kill(); } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* it has ended */ }
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task DetachingFromAnAttachedTargetThatIsFrozen_Ends_AndSaysWhatBecomesOfIt()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-frozen-{Guid.NewGuid():N}.ndjson");
        string report = Path.Combine(Path.GetTempPath(), $"drhook-runs-{Guid.NewGuid():N}.txt");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        // On Unix a shell starts the target and stays its parent. On macOS a .NET 10 process with a frozen child never sees another child's
        // end, and spins: this process would wait for ever for its worker's, with no debugger in it (measured 2026-12-23). The shell does not
        // use `wait`, which returns when the job is frozen: the shell would end, and Linux ends a frozen process group whose parent is gone.
        ProcessStartInfo start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll(), "say-running", report })
            : new ProcessStartInfo("/bin/bash", new[] { "-c", "set -m; \"$0\" \"$1\" say-running \"$2\" > /dev/null 2>&1 & p=$!; echo $p; while kill -0 $p 2> /dev/null; do sleep 0.2; done", IntegrationTargetPaths.DotnetHost(), IntegrationTargetPaths.SnapshotTargetDll(), report });
        start.RedirectStandardOutput = true;
        using Process started = Process.Start(start)!;
        int pid = OperatingSystem.IsWindows() ? started.Id : int.Parse(started.StandardOutput.ReadLine()!, System.Globalization.CultureInfo.InvariantCulture);
        if (!OperatingSystem.IsWindows()) SpawnedProcessGroups.Register(pid);
        using Process target = Process.GetProcessById(pid);
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report), TimeSpan.FromSeconds(120)), "The target says that its loop runs.");
            string attach = await tools.Attach(target.Id, "stops at the beat", source, marker);
            StringAssert.Contains(attach, "\"stoppedReason\": \"breakpoint\"", $"attach: {attach}");
            if (OperatingSystem.IsWindows()) Assert.AreEqual(0, NtSuspendProcess(target.Handle), "The target is frozen.");
            else using (Process freeze = Process.Start("kill", $"-STOP {target.Id}")) freeze.WaitForExit();

            var clock = Stopwatch.StartNew();
            string detached = await tools.Detach("it cannot answer");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(29), $"The session's end is the engine's, before drhook-mcp discards the worker at 30 s; it took {clock.Elapsed}: {detached}");
            JsonElement answer = JsonDocument.Parse(detached).RootElement;
            Assert.AreEqual("debuggerLost", answer.GetProperty("status").GetString(), $"detach: {detached}");
            Assert.AreEqual("DetachNotAnswered", answer.GetProperty("cause").GetString(), $"detach: {detached}");
            if (OperatingSystem.IsWindows())
            {
                StringAssert.Contains(answer.GetProperty("disposition").GetString(), "Windows ends a process with the debugger", $"detach: {detached}");
                Assert.IsTrue(target.WaitForExit(5000), "Windows ends it with the discarded worker, as the reply says.");
            }
            else
            {
                StringAssert.Contains(answer.GetProperty("disposition").GetString(), "it is left as it is, still attached", $"detach: {detached}");
                Assert.IsFalse(target.HasExited, "DrHook only attached to it, so DrHook does not end it.");
            }
        }
        finally
        {
            if (!target.HasExited) target.Kill();
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock", report })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
