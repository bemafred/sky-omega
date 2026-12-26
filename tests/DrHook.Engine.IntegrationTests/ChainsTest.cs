using System.Diagnostics;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

// Finding 166: a condition and a log message follow members of members, with ?. past a null, and call a text's methods, on a live target.
[TestClass]
public sealed class ChainsTest
{
    [TestMethod]
    public async Task AConditionFollowsMembers_AndCallsATextsMethods()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int each = Array.FindIndex(lines, l => l.Contains("// CHAINS_EACH", StringComparison.Ordinal)) + 1;
        int within = Array.FindIndex(lines, l => l.Contains("// CHAINS_THIS", StringComparison.Ordinal)) + 1;
        var logs = new BoundedLogSink(64);
        using var session = new EngineSteppingSession(logs);
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "chains" }, cwd: null,
            source, each, hypothesis: "stops at the first order", env: null, CancellationToken.None);
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await session.ClearBreakpointsAsync("source", CancellationToken.None);
            // Every order: the null ones are told as null, and none is a fault. All of it is read, and nothing runs in the target.
            StringAssert.Contains(await session.SetBreakpointAsync(source, each, "order.Customer?.Address?.City.Length != 1 || order?.Id > 0", null,
                "{order.Id}: {order.Customer?.Name} {order.Customer?.Address?.City} {order.Customer?.Name.Length} {order.Customer?.Since?.Year}", "none", CancellationToken.None), "\"status\": \"added\"");
            // By way of getters that run: each makes a new value, which the next member is read from.
            StringAssert.Contains(await session.SetBreakpointAsync(source, each,
                "order.Id == 4 && order.Itself.Itself.Customer.Name == \"Ada Lovelace\" && order.Wrapped.Within.Wrapped.Within.Customer.Address.City.EndsWith(\"holm\") && order.Itself.Customer.Name.Length == 12", null,
                "{order.Customer.Name.StartsWith(\"Ada\")} {order.Customer.Name.ToUpper()} {order.Wrapped.Within.Id}", "none", CancellationToken.None), "\"status\": \"added\"");
            StringAssert.Contains(await session.SetBreakpointAsync(source, within, "this.Id == 3 && this.Customer.Name.Contains(\"love\", StringComparison.OrdinalIgnoreCase) && this.Customer.Address == null", null, "in {this.Id}", "none", CancellationToken.None), "\"status\": \"added\"");
            StringAssert.Contains(await session.SetBreakpointAsync(source, each, "order.Id == 2 && order.Customer.Name.StartsWith(\"A\")", null, null, null, CancellationToken.None), "\"status\": \"added\"");
            StringAssert.Contains(await session.SetBreakpointAsync(source, each, "order.Id == 3 && order.Broken.Length == 1", null, null, null, CancellationToken.None), "\"status\": \"added\"");
            StringAssert.Contains(await session.SetExceptionBreakpointAsync("System.InvalidOperationException", "first-chance", condition: "ex.InnerException.Message.StartsWith(\"inner\") && ex.InnerException.Message == \"inner cause\"",
                hitCount: null, logMessage: "{ex.InnerException.InnerException?.Message}", suspend: null, CancellationToken.None), "\"status\": \"added\"");

            string aNull = await session.ContinueAsync("a null on the way is a fault", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(aNull, "conditionError", aNull);
            string broken = await session.ContinueAsync("a getter that throws is a fault", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(broken, "conditionError", broken);
            string thrown = await session.ContinueAsync("the exception's own chain", waitForBreakpoint: true, CancellationToken.None);
            StringAssert.Contains(thrown, "\"stoppedReason\": \"exception:FirstChance\"", thrown);
            StringAssert.Contains(thrown, "\"topFrame\": \"Program.<Main>$ @", "The method that threw is on top, on .NET 11 too (finding 168).");

            string all = string.Join("|", logs.Peek().Records.Select(l => l.Message));
            foreach (string told in new[]
                     {
                         "2: null null null null", "3: Ada Lovelace null 12 null", "4: Ada Lovelace Stockholm 12 2026", "True ADA LOVELACE 4", "in 3",
                         "'order.Customer' is null, so it has no 'Name'", "'order.Broken' threw System.FormatException", "|null",
                     })
                StringAssert.Contains(all, told, all);
            // Order 4's condition calls Itself three times and Wrapped and Within twice each; its message calls Wrapped and Within once more.
            StringAssert.Contains(await session.InspectVariablesAsync(0, null, CancellationToken.None), "\"value\": 9", "What only reads ran nothing: Runs is the getters' own count.");
        }
        finally
        {
            session.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
