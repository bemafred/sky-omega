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
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class NamesAndTextTest
{
    [TestMethod]
    public async Task AnExceptionBreakpoint_ReadsTheExceptionInFlight_AsEx()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int from = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NAMES_FROM_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "names-and-text" }, source, from, "stops before the first name");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await tools.BreakException("System.InvalidOperationException", "first-chance", "ex.Message == \"no greeting for Ed\"", logMessage: "threw: {ex.Message}", suspend: "all");

            string stop = await tools.Continue("stops at the throw");

            StringAssert.Contains(stop, "\"stoppedReason\": \"exception:FirstChance\"", $"The condition on ex.Message holds: {stop}");
            Assert.AreEqual("threw: no greeting for Ed", string.Join(" | ", JsonDocument.Parse(tools.DrainLog()).RootElement.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("message").GetString())), "The log message has the exception's text.");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [TestMethod]
    public async Task AFunctionBreakpoint_StandsAtEveryMethodItsNameFits()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int from = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// NAMES_FROM_HERE", StringComparison.Ordinal)) + 1;
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "names-and-text" }, source, from, "stops before the first name");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            // A bare name: two overloads on one type, and one on another. A local function goes by its own name.
            string greet = await tools.BreakFunction("Greet");
            CollectionAssert.AreEquivalent(new[] { "Names.Greeter.Greet(whom, instead)", "Names.Greeter.Greet(times)", "Names.Other.Greet(whom)" },
                JsonDocument.Parse(greet).RootElement.GetProperty("methods").EnumerateArray().Select(m => m.GetString()).ToArray(), $"greet: {greet}");
            string one = await tools.BreakFunction("Other.Greet", "whom == \"Cy\"", logMessage: "other greets {whom}", suspend: "none");
            Assert.AreEqual(1, JsonDocument.Parse(one).RootElement.GetProperty("methods").GetArrayLength(), $"Other.Greet: {one}");
            StringAssert.Contains(await tools.BreakFunction("Shout", logMessage: "shouts {whom}", suspend: "none"), "Shout(whom)", "The local function is found.");

            StringAssert.Contains(await tools.BreakFunction("NoSuchMethod"), "no loaded module with a PDB has a method called NoSuchMethod", "An unknown name is refused, saying where it was looked for.");
            StringAssert.Contains(await tools.BreakFunction("Object.ToString"), "\"status\": \"added\"", "With its type, the framework's method is found.");
            int toString = JsonDocument.Parse(await tools.BreakList()).RootElement.GetProperty("function").EnumerateArray().Single(f => f.GetProperty("function").GetString() == "Object.ToString").GetProperty("id").GetInt32();
            await tools.BreakRemove(toString);

            string first = await tools.Continue("Greet(whom, instead)");
            StringAssert.Contains(first, "Names.Greeter.Greet @", $"The first stop: {first}");
            StringAssert.Contains(await tools.Locals("whom is Bo", depth: 0), "\"string\": \"Bo\"", "It is the overload with a text.");
            string second = await tools.Continue("Greet(times)");
            StringAssert.Contains(second, "Names.Greeter.Greet @", $"The second stop: {second}");
            StringAssert.Contains(await tools.Locals("times is 3", depth: 0), "\"value\": 3", "It is the other overload.");
            string third = await tools.Continue("Other.Greet");
            StringAssert.Contains(third, "Names.Other.Greet @", $"The third stop: {third}");

            // Removed by its one id, it stops at none of its places, and the target runs to its end.
            int id = JsonDocument.Parse(greet).RootElement.GetProperty("id").GetInt32();
            StringAssert.Contains(await tools.BreakRemove(id), "\"function\": \"Greet\"", "The breakpoint is removed.");
            string end = await tools.Continue("ends");
            StringAssert.Contains(end, "\"stoppedReason\": \"processExited\"", $"end: {end}");
            string logged = string.Join(" | ", JsonDocument.Parse(tools.DrainLog()).RootElement.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("message").GetString()));
            StringAssert.Contains(logged, "shouts Di", $"The local function's logpoint logged: {logged}");
            Assert.AreEqual("", string.Join("; ", JsonDocument.Parse(tools.DrainAnomalies()).RootElement.GetProperty("anomalies").EnumerateArray().Where(a => a.GetProperty("kind").GetString() != "LaunchRepeated").Select(a => a.GetRawText())), "Nothing went wrong.");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
