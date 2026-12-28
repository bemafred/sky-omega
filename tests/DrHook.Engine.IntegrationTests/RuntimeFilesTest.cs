// Layer 1 — INTEGRATION TEST: a program that DrHook started and ended leaves none of its runtime's files in the temporary directory.
//
// On Linux and macOS a .NET program has three there while it runs: its diagnostic socket and the debugger's two pipes. Its runtime deletes them
// when it ends by itself, and not when a signal ends it. Until 2026-12-23 every drhook_stop of a program with no handler for its exit request left
// three, and every drhook_kill one (finding 147). An attached program is not DrHook's, and neither are its files. The names carry the process's
// start as well as its PID: on omega 524 PIDs occurred more than once among the files left there.

using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine.Interop;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class RuntimeFilesTest
{
    [TestMethod]
    public async Task ALaunchedProgramThatDrHookEnds_LeavesNoFiles_AndAnAttachedOnesAreNotTouched()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("On Windows they are named pipes, which end with their process.");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-files-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, marker, "stops at the beat");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            int stopped = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
            string its = $"*-{stopped}-{ProcessLifetime.DisambiguationKeyOf(stopped)}*";
            Assert.AreEqual(3, Directory.GetFiles(Path.GetTempPath(), its).Length, "While it runs it has its socket and the debugger's two pipes.");
            string stop = await tools.Stop("ended by its exit request");
            Assert.AreEqual(0, Directory.GetFiles(Path.GetTempPath(), its).Length, $"None is left when drhook_stop answers: {stop}");

            launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, marker, "stops at the beat");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            int killed = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
            its = $"*-{killed}-{ProcessLifetime.DisambiguationKeyOf(killed)}*";
            string kill = await tools.Kill("ended by force");
            Assert.AreEqual(0, Directory.GetFiles(Path.GetTempPath(), its).Length, $"None is left when drhook_kill answers: {kill}");

            its = "drhook-files-none";
            using Process attached = Process.Start(new ProcessStartInfo(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll(), "say-running" }) { RedirectStandardOutput = true })!;
            try
            {
                Assert.AreEqual("running", attached.StandardOutput.ReadLine(), "The target says that its own code runs.");
                string attach = await tools.Attach(attached.Id, "stops at the beat", source, marker);
                StringAssert.Contains(attach, "\"stoppedReason\": \"breakpoint\"", $"attach: {attach}");
                await tools.Detach("runs on");
                Assert.IsFalse(attached.HasExited, "It runs on after the detach.");
                its = $"*-{attached.Id}-{ProcessLifetime.DisambiguationKeyOf(attached.Id)}*";
                Assert.AreEqual(1, Directory.GetFiles(Path.GetTempPath(), "dotnet-diagnostic" + its[1..]).Length, "Its socket is its own, and is still there.");
            }
            finally
            {
                attached.Kill();
                attached.WaitForExit();
                foreach (string file in Directory.GetFiles(Path.GetTempPath(), its)) File.Delete(file); // this test's own program
            }
        }
        finally
        {
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
