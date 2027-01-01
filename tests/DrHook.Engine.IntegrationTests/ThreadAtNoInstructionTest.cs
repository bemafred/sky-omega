// Layer 1 — INTEGRATION TEST: a target that can neither halt nor end, for a thread of it runs where there is no instruction, is told as that.
//
// On GitHub's Windows arm64 runner .NET's own pass over a breakpoint now and then leaves a thread so (finding 180, read from a dump): the processor's
// single step that ends the pass does not come, the thread runs on into a word that is no instruction, and .NET answers each "illegal instruction" it
// raises there with "go on". The runtime waits for that thread without a limit. Until 2027-01-01 DrHook said of it that the target did not halt, and why
// was not known; with no evaluation under way it said only that no stop came within the wait, and a test that met it failed with no word of the cause
// (Build and test 53097458895).
//
// No test can bring .NET's fault about. The flawed target's getter Work.RunsWhereNoInstructionIs brings the same state about: its thread runs at the
// first word of a zeroed page, a handler of its own answers each illegal instruction with "go on", and the runtime takes the thread to be in managed
// code (probe 184). DrHook reads it from outside, with nothing asked of .NET (ThreadAtNoInstruction).
//
// Windows arm64: there alone .NET leans on the processor's single step, and the getter and the reading are written for it.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class ThreadAtNoInstructionTest
{
    private const string OnlyThere = "Windows arm64 alone: .NET leans on the processor's single step there, and the flawed target's getter is written for it.";

    // With no evaluation under way and no halt asked for: the session's wait says only that no stop came, and the look, asked for, says why none can.
    [TestMethod]
    public void AThreadAtNoInstruction_IsFoundWhenTheSessionLooks_AndTheSessionEndsByIt()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64) Assert.Inconclusive(OnlyThere);
        var anomalies = new BoundedAnomalySink(64);
        DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll(), "at-no-instruction" },
            workingDirectory: null, sink: anomalies, entryModule: "DrHookFlawedTarget");
        int pid = session.ProcessId;
        try
        {
            Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the entry-module hold.");
            Assert.IsNull(session.LookForAThreadAtNoInstruction(), "A target that stands at a stop has no such thread, and the session is as it was.");
            Assert.IsFalse(session.IsDebuggerLost, "A look that finds nothing loses nothing.");

            session.Resume();
            // The target's thread comes to that place by itself, and no event tells of it: the session is asked again until it has read the thread there.
            StopInfo? stop = null;
            var clock = Stopwatch.StartNew();
            while (stop is null && clock.Elapsed < TimeSpan.FromSeconds(60))
                stop = session.WaitForStop(TimeSpan.FromMilliseconds(500)) ?? session.LookForAThreadAtNoInstruction(); // time: asks again

            Assert.IsNotNull(stop, "The thread is read where it stands, within 60 s.");
            Assert.AreEqual(StopReason.DebuggerLost, stop.Reason, "A target that cannot halt is lost to the debugger.");
            Assert.IsNotNull(stop.ThreadAtNoInstruction, "The stop carries the thread.");
            Assert.IsFalse(stop.HaltNotAnswered || stop.DetachNotAnswered || stop.ExitNotDelivered || stop.DebuggerError is not null, "It is the one cause.");
            using (Process target = Process.GetProcessById(pid))
                CollectionAssert.Contains(target.Threads.Cast<ProcessThread>().Select(t => t.Id).ToList(), stop.ThreadAtNoInstruction.OsThreadId, "It is a thread of the target.");
            Assert.AreSame(stop, session.WaitForStop(TimeSpan.FromSeconds(5)), "Every later wait returns it.");
            DebuggerLostException refused = Assert.ThrowsExactly<DebuggerLostException>(() => session.Pause(), "A halt is not asked for: it would never be answered.");
            StringAssert.Contains(refused.Message, "where there is no instruction");
            EngineAnomaly told = anomalies.Peek().Anomalies.Single(a => a.Kind == AnomalyKind.ThreadAtNoInstruction);
            Assert.AreEqual(pid.ToString(System.Globalization.CultureInfo.InvariantCulture), told.Context!["pid"]);
        }
        finally
        {
            session.Dispose();
            try { using Process target = Process.GetProcessById(pid); Assert.IsTrue(target.WaitForExit(5000), "DrHook launched the target, so DrHook ends it."); }
            catch (ArgumentException) { /* it has ended */ }
        }
    }

    // ADR-023 decision 8 with its cause: the evaluated getter puts its own thread at that place, the halt is not answered, and the reply names the thread.
    [TestMethod]
    public async Task ATargetThatDoesNotHaltForAnEvaluation_BecauseAThreadIsAtNoInstruction_SaysSo_AndTheNextSessionWorks()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64) Assert.Inconclusive(OnlyThere);
        string source = IntegrationTargetPaths.FlawedTargetSource();
        string[] lines = File.ReadAllLines(source);
        int begins = Array.FindIndex(lines, l => l.Contains("// MAIN_BEGINS_HERE", StringComparison.Ordinal)) + 1;
        int lap = Array.FindIndex(lines, l => l.Contains("// LAP_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-no-instruction-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.FlawedTargetDll(), "laps", "2", "400", "main-waits" }, source, begins, "stops before the threads' laps are counted");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
            using Process target = Process.GetProcessById(pid);
            string set = await tools.BreakSource(source, lap, "work.RunsWhereNoInstructionIs == 1");
            StringAssert.Contains(set, "\"id\"", $"The breakpoint is set: {set}");

            var clock = Stopwatch.StartNew();
            string continued = await tools.Continue("the target does not halt, and the session says which thread keeps it from halting");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(29), $"The session's end is the engine's, before drhook-mcp discards the worker at 30 s; it took {clock.Elapsed}: {continued}");
            JsonElement answer = JsonDocument.Parse(continued).RootElement;
            Assert.AreEqual("debuggerLost", answer.GetProperty("stoppedReason").GetString(), $"continue: {continued}");
            Assert.AreEqual(15000, answer.GetProperty("haltNotAnswered").GetProperty("boundMs").GetInt32(), $"continue: {continued}");
            int thread = answer.GetProperty("threadAtNoInstruction").GetProperty("osThreadId").GetInt32();
            StringAssert.Contains(answer.GetProperty("evaluation").GetString(), $"It did not halt within 15 s when DrHook asked it to. Its thread {thread} runs at 0x", $"continue: {continued}");
            StringAssert.Contains(answer.GetProperty("prompt").GetString(), "where there is no instruction", $"continue: {continued}");
            Assert.IsFalse(continued.Contains("Why is not known", StringComparison.Ordinal), $"The cause was read, so it is not called unknown: {continued}");
            Assert.IsTrue(target.WaitForExit(5000), "DrHook launched it, so DrHook ends it.");
            string kept = supervisor.DrainAnomaliesAsJson();
            StringAssert.Contains(kept, "\"HaltNotAnswered\"", "The record is kept.");
            StringAssert.Contains(kept, "\"osThreadId\"", "And it names the thread.");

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

    // Through drhook_pause: the target runs, one of its threads comes to that place, and a pause gets no answer. The reply says why none can come.
    [TestMethod]
    public async Task APauseOfATargetWhoseThreadIsAtNoInstruction_EndsTheSession_AndSaysWhy()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64) Assert.Inconclusive(OnlyThere);
        string source = IntegrationTargetPaths.FlawedTargetSource();
        int begins = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NO_INSTRUCTION_BEGINS_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-no-instruction-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.FlawedTargetDll(), "at-no-instruction" }, source, begins, "stops before the thread is started");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
            using Process target = Process.GetProcessById(pid);
            string running = await tools.Continue("it runs on", waitForBreakpoint: false);
            StringAssert.Contains(running, "running", $"continue: {running}");

            // A pause that comes before the thread has come to that place is answered: the target is let run again, and asked again.
            string paused = await tools.Pause("no answer can come");
            for (int asked = 1; asked < 5 && paused.Contains("\"stoppedReason\": \"pause\"", StringComparison.Ordinal); asked++)
            {
                await tools.Continue("it runs on", waitForBreakpoint: false);
                paused = await tools.Pause("no answer can come");
            }
            JsonElement answer = JsonDocument.Parse(paused).RootElement;
            Assert.AreEqual("debuggerLost", answer.GetProperty("stoppedReason").GetString(), $"pause: {paused}");
            int thread = answer.GetProperty("threadAtNoInstruction").GetProperty("osThreadId").GetInt32();
            StringAssert.Contains(answer.GetProperty("prompt").GetString(), $"can neither halt nor end. Its thread {thread} runs at 0x", $"pause: {paused}");
            StringAssert.Contains(answer.GetProperty("prompt").GetString(), "DrHook launched the target, so it is ended through the operating system", $"pause: {paused}");
            Assert.IsTrue(target.WaitForExit(5000), "DrHook launched it, so DrHook ends it.");
            StringAssert.Contains(supervisor.DrainAnomaliesAsJson(), "\"ThreadAtNoInstruction\"", "The record is kept.");
        }
        finally
        {
            if (pid != 0) try { Process.GetProcessById(pid).Kill(); } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* it has ended */ }
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
