// Layer 1 — INTEGRATION TEST: a tool that finds nothing says why.
//
// Probe 145 called every drhook tool in every state a session can be in (2026-12-23). None lost the debugger, and these answers
// were wrong or said too little: drhook_locals at a Pause stop gave no variables and no reason; after a stop that no reply had told, it did not say that the
// target had stopped, or where; drhook_expand gave one text for a wrong name, a null and a number; and drhook_snapshot
// called a target that was killed at its stop held, and told the operator to continue it.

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
public sealed class AnswersTest
{
    [TestMethod]
    public async Task AToolThatFindsNothing_SaysWhy()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int beat = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-answers-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        int pid = 0;
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, beat, "stops at the beat");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();

            // At a stop: whose variables, and what an expansion met.
            StringAssert.Contains(await tools.Locals("n is 1"), $"\"frame\": \"Worker.Compute @ Program.cs:{beat}\"", "The variables' frame is named.");
            StringAssert.Contains(await tools.Expand("n", "a number"), "'n' is 1, a value with no children", "A number has no children.");
            string unknown = await tools.Expand("m", "no such variable");
            StringAssert.Contains(unknown, "There is no variable 'm' at this stop. There are: ", $"A wrong name is told, with those there are: {unknown}");
            StringAssert.Contains(unknown, "\"status\": \"error\"", "A wrong name is an error.");
            StringAssert.Contains(await tools.Expand("label", "a text, which has no child", "Size"), "'label' has no child 'Size'. It has none.", "A wrong path is told where it ends.");

            // A stop that came while no request waited, told by no reply yet.
            await tools.Continue("runs to the next beat", waitForBreakpoint: false);
            string untold = await tools.Locals("asked before anyone said that it stopped");
            var waited = Stopwatch.StartNew();
            while (untold.Contains("The target is running", StringComparison.Ordinal) && waited.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(50); // time: asks again
                untold = await tools.Locals("asked before anyone said that it stopped");
            }
            StringAssert.Contains(untold, "The target has stopped (breakpoint) since the last reply", $"The stop is told with the variables: {untold}");

            // A Pause stop names no thread.
            await tools.BreakClear();
            await tools.Continue("tells the stop", waitForBreakpoint: true);
            await tools.Continue("runs", waitForBreakpoint: false);
            await tools.Pause("halts");
            StringAssert.Contains(await tools.Locals("nothing to read"), "This stop names no thread", "No variables, and why.");
            StringAssert.Contains(await tools.Expand("n", "nothing to read"), "This stop names no thread", "Nothing to expand, and why.");

            // Killed where it stood: it is gone, not held.
            long? start = OperatingSystem.IsWindows() ? null : ProcessLifetime.StartOf(pid);
            using (Process target = Process.GetProcessById(pid))
            {
                target.Kill();
                Assert.IsTrue(SpinWait.SpinUntil(() => start is long since ? ProcessLifetime.HasEnded(pid, since) == true : target.HasExited, TimeSpan.FromSeconds(120)), "The kill has ended it.");
            }
            StringAssert.Contains(await tools.Snapshot(pid, "it is gone"), "is not running", "A target killed at its stop is not called held.");
            StringAssert.Contains(await tools.Locals("it is gone"), "\"stoppedReason\": \"processExited\"", "The session tells its end.");
            Assert.AreEqual("", string.Join("; ", JsonDocument.Parse(tools.DrainAnomalies()).RootElement.GetProperty("anomalies").EnumerateArray().Where(a => a.GetProperty("kind").GetString() != "LaunchRepeated").Select(a => a.GetRawText())), "Nothing went wrong.");
        }
        finally
        {
            await tools.Stop("the session ends");
            if (pid != 0) try { Process.GetProcessById(pid).Kill(); } catch { /* it has ended */ }
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
