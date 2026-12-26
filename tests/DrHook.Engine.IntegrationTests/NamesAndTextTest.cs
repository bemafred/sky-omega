// Layer 1 — INTEGRATION TEST: a method found by the name a person would write, and texts in conditions and log messages.
//
// DrHook audit 2026-12-15, items 5 and 8, both seen live on 2026-12-23. drhook_break_function's own example, a bare method name, was
// refused, and with overloads only the first was armed. An exception breakpoint's `ex`, promised by its tool, resolved to
// nothing, and a text had no value in a condition or a log message, so {ex.Message} could not have worked either.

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
public sealed class NamesAndTextTest
{
    [TestMethod]
    public async Task AnExceptionBreakpoint_ReadsTheExceptionInFlight_AsEx()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int from = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NAMES_FROM_HERE", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(64);
        using var session = new EngineSteppingSession(logs);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "names-and-text" }, cwd: null,
            source, from, hypothesis: "stops before the first name", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await session.SetExceptionBreakpointAsync("System.InvalidOperationException", "first-chance", condition: "ex.Message == \"no greeting for Ed\"",
                hitCount: null, logMessage: "threw: {ex.Message}", suspend: "all", CancellationToken.None);

            string stop = await session.ContinueAsync("stops at the throw", waitForBreakpoint: true, CancellationToken.None);

            StringAssert.Contains(stop, "\"stoppedReason\": \"exception:FirstChance\"", $"The condition on ex.Message holds: {stop}");
            Assert.AreEqual("threw: no greeting for Ed", string.Join(" | ", logs.Drain().Records.Select(r => r.Message)), "The log message has the exception's text.");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [TestMethod]
    public async Task AFunctionBreakpoint_StandsAtEveryMethodItsNameFits()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int from = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NAMES_FROM_HERE", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(64);
        var anomalies = new BoundedAnomalySink(64);
        using var session = new EngineSteppingSession(new CompositeEventSink(logs, anomalies));
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "names-and-text" }, cwd: null,
            source, from, hypothesis: "stops before the first name", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            // A bare name: two overloads on one type, and one on another. A local function goes by its own name.
            string greet = await session.SetFunctionBreakpointAsync("Greet", null, null, null, null, CancellationToken.None);
            CollectionAssert.AreEquivalent(new[] { "Names.Greeter.Greet(whom, instead)", "Names.Greeter.Greet(times)", "Names.Other.Greet(whom)" },
                JsonDocument.Parse(greet).RootElement.GetProperty("methods").EnumerateArray().Select(m => m.GetString()).ToArray(), $"greet: {greet}");
            string one = await session.SetFunctionBreakpointAsync("Other.Greet", condition: "whom == \"Cy\"", hitCount: null, logMessage: "other greets {whom}", suspend: "none", CancellationToken.None);
            Assert.AreEqual(1, JsonDocument.Parse(one).RootElement.GetProperty("methods").GetArrayLength(), $"Other.Greet: {one}");
            StringAssert.Contains(await session.SetFunctionBreakpointAsync("Shout", null, null, "shouts {whom}", "none", CancellationToken.None), "Shout(whom)", "The local function is found.");

            StringAssert.Contains(await session.SetFunctionBreakpointAsync("NoSuchMethod", null, null, null, null, CancellationToken.None), "no loaded module with a PDB has a method called NoSuchMethod", "An unknown name is refused, saying where it was looked for.");
            StringAssert.Contains(await session.SetFunctionBreakpointAsync("Object.ToString", null, null, null, null, CancellationToken.None), "\"status\": \"added\"", "With its type, the framework's method is found.");
            int toString = JsonDocument.Parse(session.ListBreakpoints()).RootElement.GetProperty("function").EnumerateArray().Single(f => f.GetProperty("function").GetString() == "Object.ToString").GetProperty("id").GetInt32();
            await session.RemoveByIdAsync(toString, CancellationToken.None);

            string first = await session.ContinueAsync("Greet(whom, instead)", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(first, "Names.Greeter.Greet @", $"The first stop: {first}");
            StringAssert.Contains(await session.InspectVariablesAsync(0, "whom is Bo", CancellationToken.None), "\"string\": \"Bo\"", "It is the overload with a text.");
            string second = await session.ContinueAsync("Greet(times)", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(second, "Names.Greeter.Greet @", $"The second stop: {second}");
            StringAssert.Contains(await session.InspectVariablesAsync(0, "times is 3", CancellationToken.None), "\"value\": 3", "It is the other overload.");
            string third = await session.ContinueAsync("Other.Greet", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(third, "Names.Other.Greet @", $"The third stop: {third}");

            // Removed by its one id, it stops at none of its places, and the target runs to its end.
            int id = JsonDocument.Parse(greet).RootElement.GetProperty("id").GetInt32();
            StringAssert.Contains(await session.RemoveByIdAsync(id, CancellationToken.None), "\"function\": \"Greet\"", "The breakpoint is removed.");
            string end = await session.ContinueAsync("ends", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(end, "\"stoppedReason\": \"processExited\"", $"end: {end}");
            string logged = string.Join(" | ", logs.Drain().Records.Select(r => r.Message));
            StringAssert.Contains(logged, "shouts Di", $"The local function's logpoint logged: {logged}");
            Assert.AreEqual("", string.Join("; ", anomalies.Drain().Anomalies.Where(a => a.Kind != AnomalyKind.LaunchRepeated).Select(a => $"{a.Kind} {a.Operation}: {a.Observed}")), "Nothing went wrong.");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
