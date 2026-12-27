// Layer 1 — INTEGRATION TEST: a program that hangs is diagnosed from start to finish (ADR-018, finding 148).
//
// Two threads each hold one account's lock and wait for the other's. Until 2026-12-23 an attach needed a breakpoint, which such a program never reaches, a pause named
// no thread, and nothing told which lock or whose. .NET 10 and 11 tell it in different ways, and a System.Threading.Lock is told in a third; the answers are the same.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class HangTest
{
    [TestMethod]
    [DataRow("account", "monitor", "Account", "to")]
    [DataRow("lock-type", "Lock", "System.Threading.Lock", "to.Gate")]
    public async Task ADeadlock_IsToldWithItsThreads_ItsLocks_AndWhoHoldsThem(string mode, string kind, string type, string variable)
    {
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-hang-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        using Process target = Process.Start(new ProcessStartInfo(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.FlawedTargetDll(), "transfers", mode }) { RedirectStandardOutput = true })!;
        try
        {
            Assert.AreEqual("each holds one lock", target.StandardOutput.ReadLine(), "Both threads hold their first lock, and go on to the second.");
            Thread.Sleep(1000); // to the second is a few instructions
            var clock = Stopwatch.StartNew();
            string attach = await tools.Attach(target.Id, "it hangs: two threads wait for each other");
            JsonNode attached = JsonNode.Parse(attach)!;
            Assert.AreEqual("attached", (string?)attached["status"], $"attach: {attach}");
            Assert.AreEqual("pause", (string?)attached["stoppedReason"], $"attach: {attach}");
            Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(30), $"It halts at once, and waits for no breakpoint; it took {clock.Elapsed}.");

            string told = await tools.Threads("each waits for a lock the other holds");
            JsonNode threads = JsonNode.Parse(told)!;
            JsonNode there = threads["threads"]!.AsArray().Single(t => (string?)t!["name"] == "savings to salary")!;
            JsonNode back = threads["threads"]!.AsArray().Single(t => (string?)t!["name"] == "salary to savings")!;
            foreach ((JsonNode waiting, JsonNode holding) in new[] { (there, back), (back, there) })
            {
                Assert.AreEqual(kind, (string?)waiting["waitsFor"]!["kind"], $"threads: {told}");
                Assert.AreEqual(type, (string?)waiting["waitsFor"]!["type"], $"threads: {told}");
                CollectionAssert.AreEqual(new[] { variable }, waiting["waitsFor"]!["variables"]!.AsArray().Select(v => (string?)v).ToArray(), $"threads: {told}");
                Assert.AreEqual((int)holding["thread"]!, (int)waiting["waitsFor"]!["heldBy"]!["thread"]!, $"threads: {told}");
                Assert.AreEqual((string?)holding["name"], (string?)waiting["waitsFor"]!["heldBy"]!["name"], $"threads: {told}");
                StringAssert.StartsWith((string?)waiting["stack"]![(int)waiting["waitsFor"]!["frame"]!], "Bank.Transfer @ Program.cs:", $"threads: {told}");
            }
            JsonNode circle = threads["deadlocks"]!.AsArray().Single()!;
            CollectionAssert.AreEquivalent(new[] { (int)there["thread"]!, (int)back["thread"]! }, circle.AsArray().Select(id => (int)id!).ToArray(), $"threads: {told}");
            StringAssert.StartsWith((string?)threads["prompt"], "DEADLOCK: thread ", $"threads: {told}");
            Assert.IsTrue(threads["threads"]!.AsArray().Any(t => t!["waitsFor"] is null && t["stack"]!.AsArray().Any(f => ((string)f!).Contains("Thread.Join", StringComparison.Ordinal))), $"main waits for no lock: {told}");

            // The variables of a thread and a frame that are named, and of none that is not.
            int thread = (int)there["thread"]!, frame = (int)there["waitsFor"]!["frame"]!;
            string locals = await tools.Locals("the amount is 10", 0, thread, frame);
            Assert.AreEqual(10, (int)JsonNode.Parse(locals)!["variables"]!.AsArray().Single(v => (string?)v!["name"] == "amount")!["value"]!, $"locals: {locals}");
            string to = await tools.Expand("to", "the salary account", "", thread, frame);
            Assert.IsTrue(JsonNode.Parse(to)!["children"]!.AsArray().Any(c => (string?)c!["string"] == "salary"), $"expand: {to}");
            StringAssert.Contains(await tools.Locals("no thread is named"), "drhook_threads shows every thread", "A Pause stop has no thread to fall back on.");
            StringAssert.Contains(await tools.Locals("no such frame", 0, thread, 99), "There is no frame 99", "A frame that is not there is told.");
            StringAssert.Contains(await tools.Locals("no such thread", 0, 1), "There is no managed thread 1 at this stop", "A thread that is not there is told.");

            StringAssert.Contains(await tools.Continue("hangs on", waitForBreakpoint: false), "\"status\": \"running\"", "It is let go.");
            StringAssert.Contains(await tools.Threads("it runs"), "The target is running", "Threads are read at a stop.");
            StringAssert.Contains(await tools.Detach("hangs on"), "\"status\": \"detached\"", "The session ends.");
            Assert.IsFalse(target.HasExited, "It hangs on, as it did.");
            Assert.AreEqual("", string.Join("; ", JsonNode.Parse(supervisor.DrainAnomaliesAsJson())!["anomalies"]!.AsArray().Select(a => a!.ToJsonString())), "Nothing went wrong.");
        }
        finally
        {
            if (!target.HasExited) target.Kill();
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }

    [TestMethod]
    public async Task AtABreakpoint_TheStopsOwnThreadComesFirst_AndACallersVariablesCanBeRead()
    {
        string source = IntegrationTargetPaths.FlawedTargetSource();
        int use = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// USE_HERE", StringComparison.Ordinal)) + 1;
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-hang-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        try
        {
            string launch = await tools.Launch(IntegrationTargetPaths.DotnetHost(), new[] { "exec", IntegrationTargetPaths.FlawedTargetDll() }, source, use, "stops in Use");
            StringAssert.Contains(launch, "\"stoppedReason\": \"breakpoint\"", $"launch: {launch}");
            string told = await tools.Threads("main stopped, side runs beside it");
            JsonNode[] threads = JsonNode.Parse(told)!["threads"]!.AsArray().Select(t => t!).ToArray();
            Assert.IsTrue((bool?)threads[0]["stoppedHere"] == true, $"threads: {told}");
            StringAssert.Contains((string?)threads[0]["stack"]![0], "Use", $"threads: {told}");
            Assert.AreEqual(1, threads.Count(t => t["stoppedHere"] is not null), $"Only one thread stopped: {told}");
            Assert.IsTrue(threads.Any(t => (string?)t["name"] == "side"), $"threads: {told}");
            Assert.IsNull(JsonNode.Parse(told)!["deadlocks"], $"threads: {told}");

            // Frame 1 of the stop's own thread: the caller, whose `holder` the callee was given.
            string caller = await tools.Locals("main's holder and n", 0, thread: null, frame: 1);
            Assert.IsTrue(JsonNode.Parse(caller)!["variables"]!.AsArray().Any(v => (string?)v!["name"] == "holder" && (string?)v["typeName"] == "Holder"), $"locals: {caller}");
            StringAssert.Contains(await tools.Attach(1, "refused", source, null), "belong together", "A file with no line is refused.");
            await tools.Stop("done");
        }
        finally
        {
            foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
                try { File.Delete(file); } catch (IOException) { /* best effort */ }
        }
    }
}
