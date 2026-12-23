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
}
