using System.Diagnostics;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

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
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "chains" }, source, each, "stops at the first order");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await tools.BreakClear("source");
            if (oneInTheGetter) StringAssert.Contains(await tools.BreakSource(source, getter, suspend: "all"), "\"status\": \"added\"");
            StringAssert.Contains(await tools.BreakSource(source, each, logMessage: "b {order.Id}", suspend: "none"), "\"status\": \"added\"");
            StringAssert.Contains(await tools.BreakSource(source, each, logMessage: "c {order.Id}", suspend: "none"), "\"status\": \"added\"");
            StringAssert.Contains(await tools.BreakSource(source, each, condition, logMessage: message, suspend: suspend), "\"status\": \"added\"");

            int stopped = 0;
            string reply;
            while (!(reply = await tools.Continue("each order in turn")).Contains("\"processExited\"", StringComparison.Ordinal))
                Assert.IsTrue(++stopped <= stops, $"stop {stopped}: {reply}");
            Assert.AreEqual(stops, stopped);
            Assert.AreEqual(logged, string.Join("|", JsonDocument.Parse(tools.DrainLog()).RootElement.GetProperty("logs").EnumerateArray().Where(l => !l.GetProperty("isFault").GetBoolean()).Select(l => l.GetProperty("message").GetString())));
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
