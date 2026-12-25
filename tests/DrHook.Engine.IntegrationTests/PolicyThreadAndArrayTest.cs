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
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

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
        var logs = new BoundedLogSink(256);
        using var session = new EngineSteppingSession(logs);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll() }, cwd: null,
            source, before, hypothesis: "stops before the beats", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            JsonElement thread = JsonDocument.Parse(launch).RootElement.GetProperty("currentState").GetProperty("thread");
            Assert.IsTrue(thread.GetInt32() > 0, $"The stop names its thread: {launch}");
            await session.ClearBreakpointsAsync(category: null, CancellationToken.None);

            // The beats call Compute with n = 1, 2, 3 and so on. n > 3 holds first at 4, and the second time at 5.
            string second = await session.SetBreakpointAsync(source, beat, "n > 3", hitCount: 2, logMessage: null, suspend: null, CancellationToken.None);
            string stop = await session.ContinueAsync("the second beat with n > 3", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(stop, "\"stoppedReason\": \"breakpoint\"", $"stop: {stop}");
            Assert.AreEqual(thread.GetInt32(), JsonDocument.Parse(stop).RootElement.GetProperty("currentState").GetProperty("thread").GetInt32(), "The beats run on the thread that stopped first.");
            string locals = await session.InspectVariablesAsync(0, "n is 5", CancellationToken.None);
            Assert.AreEqual(5, JsonDocument.Parse(locals).RootElement.GetProperty("variables").EnumerateArray().Single(v => v.GetProperty("name").GetString() == "n").GetProperty("value").GetInt32(), $"locals: {locals}");
            await session.RemoveByIdAsync(JsonDocument.Parse(second).RootElement.GetProperty("id").GetInt32(), CancellationToken.None);

            // Every third hit is logged, and nothing stops.
            StringAssert.Contains(await session.SetBreakpointAsync(source, beat, condition: null, hitCount: 3, logMessage: "n={n}", suspend: "none", CancellationToken.None, hitMode: "every"), "\"mode\": \"Multiple\"", "The policy says how it counts.");
            await session.ContinueAsync("logs every third beat", waitForBreakpoint: false, CancellationToken.None);
            var waited = Stopwatch.StartNew();
            int[] logged = [];
            while (logged.Length < 3 && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                session.WatchWhileRunning(TimeSpan.FromMilliseconds(100));
                logged = [.. logged, .. logs.Drain().Records.Select(r => int.Parse(r.Message["n=".Length..], System.Globalization.CultureInfo.InvariantCulture))];
            }
            // What was logged and where the target is tell a target that is slow from one that ran past its breakpoint: on a Windows arm64
            // runner fewer than three came in 30 s, and the test could not say which (CI run 51730003997).
            string paused = await session.PauseAsync("halts", CancellationToken.None);
            Assert.AreEqual("8, 11, 14", string.Join(", ", logged.Take(3)), $"The hits after n = 5 are counted from 1: the third is n = 8. Waited {waited.Elapsed.TotalSeconds:F1} s; "
                + $"the breakpoints: {session.ListBreakpoints()}; the pause: {paused}; the threads: {await session.ThreadsAsync(null, CancellationToken.None)}");
            Assert.AreEqual(JsonValueKind.Null, JsonDocument.Parse(paused).RootElement.GetProperty("currentState").GetProperty("thread").ValueKind, $"A Pause names no thread: {paused}");

            StringAssert.Contains(await session.SetBreakpointAsync(source, beat, null, 3, null, null, CancellationToken.None, hitMode: "each"), "Unknown hitMode 'each'", "An unknown mode is refused.");
            StringAssert.Contains(await session.SetBreakpointAsync(source, beat, null, null, null, suspend: "no", CancellationToken.None), "Unknown suspend 'no'", "An unknown suspend is refused.");
            StringAssert.Contains(await session.SetExceptionBreakpointAsync("*", "first_chance", null, null, null, null, CancellationToken.None), "Unknown phase 'first_chance'", "An unknown phase is refused.");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [TestMethod]
    public async Task AnArrayOfTwoDimensions_ShowsItsElementsByTheirIndices()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int from = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NAMES_FROM_HERE", StringComparison.Ordinal)) + 1;
        using var session = new EngineSteppingSession(new CompositeEventSink());
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "names-and-text" }, cwd: null,
            source, from, hypothesis: "stops with the arrays filled", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            string grid = await session.ExpandAsync("grid", [], "two rows of three", CancellationToken.None);
            Assert.AreEqual("[0,0]=1 [0,1]=2 [0,2]=3 [1,0]=4 [1,1]=5 [1,2]=6", string.Join(" ", JsonDocument.Parse(grid).RootElement.GetProperty("children").EnumerateArray()
                .Select(c => $"{c.GetProperty("name").GetString()}={c.GetProperty("value").GetInt32()}")), $"grid: {grid}");
            StringAssert.Contains(await session.ExpandAsync("grid", ["[1,2]"], "its last element", CancellationToken.None), "'grid/[1,2]' is 6", "An element is reached by its indices.");
            StringAssert.Contains(await session.ExpandAsync("grid", ["[2,0]"], "outside", CancellationToken.None), "'grid' has no child '[2,0]'", "An index outside is told.");

            // The indices are the program's own, from 5 and from -1.
            string five = await session.ExpandAsync("fromFive", [], "a text at [6,0]", CancellationToken.None);
            JsonElement corner = JsonDocument.Parse(five).RootElement.GetProperty("children").EnumerateArray().Single(c => c.TryGetProperty("string", out JsonElement t) && t.GetString() == "corner");
            Assert.AreEqual("[6,0]", corner.GetProperty("name").GetString(), $"fromFive: {five}");
            string reached = await session.ExpandAsync("fromFive", ["[6,0]"], "the text", CancellationToken.None);
            StringAssert.Contains(JsonDocument.Parse(reached).RootElement.GetProperty("prompt").GetString(), "is the text \"corner\"", "The element is reached by the program's own indices.");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
