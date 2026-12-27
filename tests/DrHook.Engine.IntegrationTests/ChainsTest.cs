using System.Diagnostics;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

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
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.SnapshotTargetDll(), "chains" }, source, each, "stops at the first order");
        StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
        int pid = JsonDocument.Parse(launch).RootElement.GetProperty("pid").GetInt32();
        try
        {
            await tools.BreakClear("source");
            // Every order: the null ones are told as null, and none is a fault. All of it is read, and nothing runs in the target.
            StringAssert.Contains(await tools.BreakSource(source, each, "order.Customer?.Address?.City.Length != 1 || order?.Id > 0", logMessage: "{order.Id}: {order.Customer?.Name} {order.Customer?.Address?.City} {order.Customer?.Name.Length} {order.Customer?.Since?.Year}", suspend: "none"), "\"status\": \"added\"");
            // By way of getters that run: each makes a new value, which the next member is read from.
            StringAssert.Contains(await tools.BreakSource(source, each, "order.Id == 4 && order.Itself.Itself.Customer.Name == \"Ada Lovelace\" && order.Wrapped.Within.Wrapped.Within.Customer.Address.City.EndsWith(\"holm\") && order.Itself.Customer.Name.Length == 12", logMessage: "{order.Customer.Name.StartsWith(\"Ada\")} {order.Customer.Name.ToUpper()} {order.Wrapped.Within.Id}", suspend: "none"), "\"status\": \"added\"");
            StringAssert.Contains(await tools.BreakSource(source, within, "this.Id == 3 && this.Customer.Name.Contains(\"love\", StringComparison.OrdinalIgnoreCase) && this.Customer.Address == null", logMessage: "in {this.Id}", suspend: "none"), "\"status\": \"added\"");
            StringAssert.Contains(await tools.BreakSource(source, each, "order.Id == 2 && order.Customer.Name.StartsWith(\"A\")"), "\"status\": \"added\"");
            StringAssert.Contains(await tools.BreakSource(source, each, "order.Id == 3 && order.Broken.Length == 1"), "\"status\": \"added\"");
            StringAssert.Contains(await tools.BreakException("System.InvalidOperationException", "first-chance", "ex.InnerException.Message.StartsWith(\"inner\") && ex.InnerException.Message == \"inner cause\"", logMessage: "{ex.InnerException.InnerException?.Message}"), "\"status\": \"added\"");

            string aNull = await tools.Continue("a null on the way is a fault");
            StringAssert.Contains(aNull, "conditionError", aNull);
            string broken = await tools.Continue("a getter that throws is a fault");
            StringAssert.Contains(broken, "conditionError", broken);
            string thrown = await tools.Continue("the exception's own chain");
            StringAssert.Contains(thrown, "\"stoppedReason\": \"exception:FirstChance\"", thrown);
            StringAssert.Contains(thrown, "\"topFrame\": \"Program.<Main>$ @", "The method that threw is on top, on .NET 11 too (finding 168).");

            string all = string.Join("|", JsonDocument.Parse(tools.DrainLog()).RootElement.GetProperty("logs").EnumerateArray().Select(l => l.GetProperty("message").GetString()));
            foreach (string told in new[]
                     {
                         "2: null null null null", "3: Ada Lovelace null 12 null", "4: Ada Lovelace Stockholm 12 2026", "True ADA LOVELACE 4", "in 3",
                         "'order.Customer' is null, so it has no 'Name'", "'order.Broken' threw System.FormatException", "|null",
                     })
                StringAssert.Contains(all, told, all);
            // Order 4's condition calls Itself three times and Wrapped and Within twice each; its message calls Wrapped and Within once more.
            StringAssert.Contains(await tools.Locals(depth: 0), "\"value\": 9", "What only reads ran nothing: Runs is the getters' own count.");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }
}
