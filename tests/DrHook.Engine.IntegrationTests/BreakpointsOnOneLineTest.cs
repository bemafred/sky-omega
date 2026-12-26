using System.Diagnostics;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

// Finding 167: several breakpoints on one line are each judged at each hit, also when the condition or message of one of them calls code in the
// target. The runtime asks the one set last first. A breakpoint inside the code that is called is still passed over.
[TestClass]
public sealed class BreakpointsOnOneLineTest
{
    [TestMethod]
    [DataRow("order.Itself.Id == 9", "none", "a {order.Id}", false, 0, "c 2|b 2|c 3|b 3|c 4|b 4", DisplayName = "a condition that calls and is false")]
    [DataRow("order.Itself.Id == 3", "all", "a {order.Id}", false, 1, "c 2|b 2|a 3|c 3|b 3|c 4|b 4", DisplayName = "a condition that calls and stops")]
    [DataRow("order.Broken == null", "all", "a", false, 3, "c 2|b 2|c 3|b 3|c 4|b 4", DisplayName = "a condition whose getter throws")]
    [DataRow(null, "none", "a {order.Itself.Id}", false, 0, "a 2|c 2|b 2|a 3|c 3|b 3|a 4|c 4|b 4", DisplayName = "a message that calls")]
    [DataRow("order.Itself.Id == 9", "none", "a", true, 0, "c 2|b 2|c 3|b 3|c 4|b 4", DisplayName = "a breakpoint inside the getter")]
    public async Task EachIsJudged(string? condition, string suspend, string message, bool oneInTheGetter, int stops, string logged)
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int each = Array.FindIndex(lines, l => l.Contains("// CHAINS_EACH", StringComparison.Ordinal)) + 1;
        int getter = Array.FindIndex(lines, l => l.Contains("public Order? Itself", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(64);
        using var session = new EngineSteppingSession(logs);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "chains" }, cwd: null,
            source, each, hypothesis: "stops at the first order", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await session.ClearBreakpointsAsync("source", CancellationToken.None);
            if (oneInTheGetter) StringAssert.Contains(await session.SetBreakpointAsync(source, getter, null, null, null, "all", CancellationToken.None), "\"status\": \"added\"");
            StringAssert.Contains(await session.SetBreakpointAsync(source, each, null, null, "b {order.Id}", "none", CancellationToken.None), "\"status\": \"added\"");
            StringAssert.Contains(await session.SetBreakpointAsync(source, each, null, null, "c {order.Id}", "none", CancellationToken.None), "\"status\": \"added\"");
            StringAssert.Contains(await session.SetBreakpointAsync(source, each, condition, null, message, suspend, CancellationToken.None), "\"status\": \"added\"");

            int stopped = 0;
            string reply;
            while (!(reply = await session.ContinueAsync("each order in turn", waitForBreakpoint: true, CancellationToken.None)).Contains("\"processExited\"", StringComparison.Ordinal))
                Assert.IsTrue(++stopped <= stops, $"stop {stopped}: {reply}");
            Assert.AreEqual(stops, stopped);
            Assert.AreEqual(logged, string.Join("|", logs.Peek().Records.Where(r => !r.IsFault).Select(r => r.Message)));
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
