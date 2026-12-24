// Layer 1 — INTEGRATION TEST: a source breakpoint's reply says where the breakpoint is, or that it is nowhere yet.
//
// DrHook audit 2026-12-15, item 9. DebugSession binds a source line to the next line where a statement starts, in the first
// loaded module whose PDB names the file, and leaves the breakpoint pending when no loaded module's PDB names it. Until
// then drhook_break_source reported each of these "added" at the line asked for, a pending breakpoint was in no list, a
// line after a loaded file's last statement went pending and never bound, and a launch at a misspelled path ran the
// target to its end and said only that it ended. These tests drive the session drhook-mcp's worker runs
// (EngineSteppingSession) against the Snapshot target.

using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class SourceBreakpointBindingTest
{
    [TestMethod]
    public async Task ABreakpointAtAPathNoLoadedModuleHas_IsReportedPending_AndListedUnderPending()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'SNAPSHOT_HERE' marker not found in {source}.");
        string misspelled = Path.Combine(Path.GetDirectoryName(source)!, "Progarm.cs");

        using var session = new EngineSteppingSession(new CompositeEventSink());
        int pid = 0;
        try
        {
            string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, cwd: null,
                source, marker, hypothesis: "stops in Worker.Compute", env: null, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            }

            string set = await session.SetBreakpointAsync(misspelled, marker, condition: null, hitCount: null, logMessage: null, suspend: null, CancellationToken.None);
            int id;
            using (JsonDocument doc = JsonDocument.Parse(set))
            {
                Assert.AreEqual("pending", doc.RootElement.GetProperty("status").GetString(), $"No loaded module was built from {misspelled}: {set}");
                id = doc.RootElement.GetProperty("id").GetInt32();
            }

            string listed = session.ListBreakpoints();
            using (JsonDocument doc = JsonDocument.Parse(listed))
            {
                JsonElement pending = doc.RootElement.GetProperty("pending");
                Assert.AreEqual(1, pending.GetArrayLength(), $"The pending breakpoint is listed: {listed}");
                Assert.AreEqual(id, pending[0].GetProperty("id").GetInt32(), $"listed: {listed}");
                Assert.AreEqual(1, doc.RootElement.GetProperty("source").GetArrayLength(), $"The launch's breakpoint is set: {listed}");
                Assert.AreEqual(2, doc.RootElement.GetProperty("count").GetInt32(), $"listed: {listed}");
            }
        }
        finally
        {
            try { session.Dispose(); } catch { /* idempotent */ }
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ALaunchAtAPathNoModuleHas_RunsTheTargetToItsEnd_AndNamesTheBreakpointThatNeverBound()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("EXIT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'EXIT_HERE' marker not found in {source}.");
        string misspelled = Path.Combine(Path.GetDirectoryName(source)!, "Progarm.cs");

        using var session = new EngineSteppingSession(new CompositeEventSink());
        string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll, "exit-with", "0" }, cwd: null,
            misspelled, marker, hypothesis: "the breakpoint never binds, and the target ends", env: null, CancellationToken.None);

        using JsonDocument doc = JsonDocument.Parse(launch);
        Assert.AreEqual("processExited", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
        Assert.IsTrue(doc.RootElement.TryGetProperty("neverBound", out JsonElement neverBound), $"The reply names the breakpoint that never bound: {launch}");
        Assert.AreEqual(1, neverBound.GetArrayLength(), $"launch: {launch}");
        Assert.AreEqual(misspelled, neverBound[0].GetProperty("file").GetString(), $"launch: {launch}");
        StringAssert.Contains(doc.RootElement.GetProperty("prompt").GetString(), "never bound", $"launch: {launch}");
    }

    [TestMethod]
    public async Task ALaunchWithOnlyAnotherBuildsPdb_SaysWhyTheBreakpointNeverBound()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("EXIT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'EXIT_HERE' marker not found in {source}.");

        // The target as a copy whose .pdb is another module's, and which names a path where no file is (finding 151).
        string directory = Directory.CreateTempSubdirectory("drhook-another-build-").FullName;
        try
        {
            foreach (string file in Directory.GetFiles(Path.GetDirectoryName(targetDll)!)) File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
            string copy = Path.Combine(directory, Path.GetFileName(targetDll));
            byte[] bytes = File.ReadAllBytes(copy);
            int at = bytes.AsSpan().LastIndexOf("DrHookSnapshotTarget.pdb\0"u8);
            Assert.IsTrue(at > 0, "The target names no .pdb.");
            "gone"u8.CopyTo(bytes.AsSpan(at));
            File.WriteAllBytes(copy, bytes);
            string beside = Path.ChangeExtension(copy, ".pdb");
            File.Copy(Path.ChangeExtension(typeof(DebugSession).Assembly.Location, ".pdb"), beside, overwrite: true);

            using var session = new EngineSteppingSession(new CompositeEventSink());
            string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", copy, "exit-with", "0" }, cwd: null,
                source, marker, hypothesis: "the breakpoint does not bind, and the reply says whose .pdb it is", env: null, CancellationToken.None);

            using JsonDocument doc = JsonDocument.Parse(launch);
            Assert.AreEqual("processExited", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
            StringAssert.Contains(doc.RootElement.GetProperty("prompt").GetString(), $"{Path.GetFileName(beside)} belongs to another build of it", $"launch: {launch}");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task ABreakpointOnALineWhereNoStatementStarts_IsAtTheNextLineWhereOneDoes_AndAHitStopsThere()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int marker = Array.FindIndex(lines, l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'SNAPSHOT_HERE' marker not found in {source}.");
        // The comment above Worker.Scan: no statement starts on it.
        int comment = Array.FindIndex(lines, l => l.Contains("is a ReadOnlySpan<char> argument", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(comment > 0, $"The comment above Worker.Scan was not found in {source}.");

        using var session = new EngineSteppingSession(new CompositeEventSink());
        int pid = 0;
        try
        {
            string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, cwd: null,
                source, marker, hypothesis: "stops in Worker.Compute", env: null, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            }
            await session.ClearBreakpointsAsync(category: null, CancellationToken.None);

            string set = await session.SetBreakpointAsync(source, comment, condition: null, hitCount: null, logMessage: null, suspend: null, CancellationToken.None);
            int boundLine;
            using (JsonDocument doc = JsonDocument.Parse(set))
            {
                Assert.AreEqual("added", doc.RootElement.GetProperty("status").GetString(), $"set: {set}");
                Assert.IsTrue(doc.RootElement.TryGetProperty("boundLine", out JsonElement bound), $"The reply gives the line the breakpoint is at: {set}");
                boundLine = bound.GetInt32();
                Assert.IsTrue(boundLine > comment, $"The breakpoint is at a later line than the comment {comment}: {set}");
            }

            string continued = await session.ContinueAsync("stops in Worker.Scan, at the bound line", waitForBreakpoint: true, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(continued))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"continue: {continued}");
                string top = doc.RootElement.GetProperty("currentState").GetProperty("topFrame").GetString()!;
                Assert.IsTrue(top.EndsWith($"Program.cs:{boundLine}", StringComparison.Ordinal), $"The hit stops at line {boundLine}: {continued}");
            }
        }
        finally
        {
            try { session.Dispose(); } catch { /* idempotent */ }
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }

    [TestMethod]
    public async Task ABreakpointAfterTheLastStatementOfAFileALoadedModuleWasBuiltFrom_IsRefused()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        Assert.IsTrue(File.Exists(targetDll), $"Snapshot target DLL not found at {targetDll} — build dependency missing?");
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        string[] lines = File.ReadAllLines(source);
        int marker = Array.FindIndex(lines, l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        Assert.IsTrue(marker > 0, $"'SNAPSHOT_HERE' marker not found in {source}.");

        using var session = new EngineSteppingSession(new CompositeEventSink());
        int pid = 0;
        try
        {
            string launch = await session.LaunchAsync(IntegrationTargetPaths.DotnetHost(), new[] { "exec", targetDll }, cwd: null,
                source, marker, hypothesis: "stops in Worker.Compute", env: null, CancellationToken.None);
            using (JsonDocument doc = JsonDocument.Parse(launch))
            {
                Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"launch: {launch}");
                pid = doc.RootElement.GetProperty("pid").GetInt32();
            }

            string set = await session.SetBreakpointAsync(source, lines.Length + 10, condition: null, hitCount: null, logMessage: null, suspend: null, CancellationToken.None);
            StringAssert.Contains(set, "Could not set", $"No statement starts at or after line {lines.Length + 10} of {source}: {set}");

            string listed = session.ListBreakpoints();
            using JsonDocument listDoc = JsonDocument.Parse(listed);
            Assert.AreEqual(0, listDoc.RootElement.GetProperty("pending").GetArrayLength(), $"Nothing is left pending: {listed}");
            Assert.AreEqual(1, listDoc.RootElement.GetProperty("count").GetInt32(), $"The launch's breakpoint alone: {listed}");
        }
        finally
        {
            try { session.Dispose(); } catch { /* idempotent */ }
            if (pid != 0) { try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ } }
        }
    }
}
