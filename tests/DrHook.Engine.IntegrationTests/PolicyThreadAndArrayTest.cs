// Layer 1 — INTEGRATION TEST: what a hit count counts, which thread stopped, and arrays of more than one dimension.
//
// DrHook audit 2026-12-15, items 11, 14 and 18. The tools promised the Nth matching hit, and the gate counted every hit, before the
// condition; DRHOOK.md's sampling of every 5th hit could not be asked for. No reply named the thread that stopped. An array of
// two dimensions said that it had children and gave none. A misspelled phase or suspend was taken as the default, silently.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class PolicyThreadAndArrayTest
{
    [TestMethod]
    public async Task AHitCount_CountsTheHitsWhereTheConditionHolds_AndAStopNamesItsThread()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int before = Array.FindIndex(lines, l => l.Contains("SPAN_HERE", StringComparison.Ordinal)) + 1;
        int beat = Array.FindIndex(lines, l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, source, before, "stops before the beats");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            JsonElement thread = JsonDocument.Parse(launch).RootElement.GetProperty("currentState").GetProperty("thread");
            Assert.IsTrue(thread.GetInt32() > 0, $"The stop names its thread: {launch}");
            await tools.BreakClear();

            // The beats call Compute with n = 1, 2, 3 and so on. n > 3 holds first at 4, and the second time at 5.
            string second = await tools.BreakSource(source, beat, "n > 3", 2);
            string stop = await tools.Continue("the second beat with n > 3");
            StringAssert.Contains(stop, "\"stoppedReason\": \"breakpoint\"", $"stop: {stop}");
            Assert.AreEqual(thread.GetInt32(), JsonDocument.Parse(stop).RootElement.GetProperty("currentState").GetProperty("thread").GetInt32(), "The beats run on the thread that stopped first.");
            string locals = await tools.Locals("n is 5", depth: 0);
            Assert.AreEqual(5, JsonDocument.Parse(locals).RootElement.GetProperty("variables").EnumerateArray().Single(v => v.GetProperty("name").GetString() == "n").GetProperty("value").GetInt32(), $"locals: {locals}");
            await tools.BreakRemove(JsonDocument.Parse(second).RootElement.GetProperty("id").GetInt32());

            // Every third hit is logged, and nothing stops.
            StringAssert.Contains(await tools.BreakSource(source, beat, hitCount: 3, logMessage: "n={n}", suspend: "none", hitMode: "every"), "\"mode\": \"Multiple\"", "The policy says how it counts.");
            await tools.Continue("logs every third beat", waitForBreakpoint: false);
            var waited = Stopwatch.StartNew();
            int[] logged = [];
            while (logged.Length < 3 && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(100); // time: asks again
                logged = [.. logged, .. JsonDocument.Parse(tools.DrainLog()).RootElement.GetProperty("logs").EnumerateArray().Select(l => int.Parse(l.GetProperty("message").GetString()!["n=".Length..], System.Globalization.CultureInfo.InvariantCulture))];
            }
            // What was logged and where the target is tell a target that is slow from one that ran past its breakpoint: on a Windows arm64
            // runner fewer than three came in 30 s, and the test could not say which (CI run 51730003997).
            string paused = await tools.Pause("halts");
            Assert.AreEqual("8, 11, 14", string.Join(", ", logged.Take(3)), $"The hits after n = 5 are counted from 1: the third is n = 8. Waited {waited.Elapsed.TotalSeconds:F1} s; "
                + $"the breakpoints: {await tools.BreakList()}; the pause: {paused}; the threads: {await tools.Threads()}");
            Assert.AreEqual(JsonValueKind.Null, JsonDocument.Parse(paused).RootElement.GetProperty("currentState").GetProperty("thread").ValueKind, $"A Pause names no thread: {paused}");

            StringAssert.Contains(await tools.BreakSource(source, beat, hitCount: 3, hitMode: "each"), "Unknown hitMode 'each'", "An unknown mode is refused.");
            StringAssert.Contains(await tools.BreakSource(source, beat, suspend: "no"), "Unknown suspend 'no'", "An unknown suspend is refused.");
            StringAssert.Contains(await tools.BreakException("*", "first_chance"), "Unknown phase 'first_chance'", "An unknown phase is refused.");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [TestMethod]
    public async Task AnArrayOfTwoDimensions_ShowsItsElementsByTheirIndices()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int from = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NAMES_FROM_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "names-and-text" }, source, from, "stops with the arrays filled");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            string grid = await tools.Expand("grid", "two rows of three");
            Assert.AreEqual("[0,0]=1 [0,1]=2 [0,2]=3 [1,0]=4 [1,1]=5 [1,2]=6", string.Join(" ", JsonDocument.Parse(grid).RootElement.GetProperty("children").EnumerateArray()
                .Select(c => $"{c.GetProperty("name").GetString()}={c.GetProperty("value").GetInt32()}")), $"grid: {grid}");
            StringAssert.Contains(await tools.Expand("grid", "its last element", "[1,2]"), "'grid/[1,2]' is 6", "An element is reached by its indices.");
            StringAssert.Contains(await tools.Expand("grid", "outside", "[2,0]"), "'grid' has no child '[2,0]'", "An index outside is told.");

            // The indices are the program's own, from 5 and from -1.
            string five = await tools.Expand("fromFive", "a text at [6,0]");
            JsonElement corner = JsonDocument.Parse(five).RootElement.GetProperty("children").EnumerateArray().Single(c => c.TryGetProperty("string", out JsonElement t) && t.GetString() == "corner");
            Assert.AreEqual("[6,0]", corner.GetProperty("name").GetString(), $"fromFive: {five}");
            string reached = await tools.Expand("fromFive", "the text", "[6,0]");
            StringAssert.Contains(JsonDocument.Parse(reached).RootElement.GetProperty("prompt").GetString(), "is the text \"corner\"", "The element is reached by the program's own indices.");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
