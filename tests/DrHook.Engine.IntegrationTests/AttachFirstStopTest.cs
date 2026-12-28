// What drhook_attach does before its breakpoint is set (finding 135). Until 2026-12-21 it waited 5 s for a stop of the
// target's own before it asked for a pause, and the target ran on meanwhile with no breakpoint: one that waited for a
// debugger and then worked once had its work missed in every attach. Then it asked for the pause at once, which a loaded
// machine still gave too late (CI 51172818917, Linux arm64, 2026-12-22). Now the attach holds the target itself.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Mcp;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class AttachFirstStopTest
{
    [TestMethod]
    public async Task WorkDoneOnce_AsSoonAsADebuggerIsAttached_IsStoppedAt()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// ONLY_WORK_HERE", StringComparison.Ordinal)) + 1;
        string report = Path.Combine(Path.GetTempPath(), $"drhook-attach-{Guid.NewGuid():N}.txt");

        // Not this host's child on Linux and macOS (finding 87): a shell starts it in the background, says its pid and ends.
        int pid;
        if (OperatingSystem.IsWindows())
        {
            var direct = new ProcessStartInfo(IntegrationTargetPaths.DotnetHost()) { UseShellExecute = false };
            foreach (string a in new[] { "exec", targetDll, "work-once-attached", report }) direct.ArgumentList.Add(a);
            using Process started = Process.Start(direct)!;
            pid = started.Id;
        }
        else
        {
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", IntegrationTargetPaths.DotnetHost(), "exec", targetDll, "work-once-attached", report }) shell.ArgumentList.Add(a);
            using Process started = Process.Start(shell)!;
            pid = int.Parse(started.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            started.WaitForExit();
        }
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report) && new FileInfo(report).Length > 0, TimeSpan.FromSeconds(30)), "the target did not start within 30 s");

            string attached = await tools.Attach(pid, "stops at the target's only work", source, marker);

            using JsonDocument doc = JsonDocument.Parse(attached);
            Assert.AreEqual("attached", doc.RootElement.GetProperty("status").GetString(), $"attached: {attached}");
            Assert.AreEqual("breakpoint", doc.RootElement.GetProperty("stoppedReason").GetString(), $"attached: {attached}");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void AHeldAttach_KeepsTheTargetFromItsWork_UntilItIsResumed()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// ONLY_WORK_HERE", StringComparison.Ordinal)) + 1;
        string report = Path.Combine(Path.GetTempPath(), $"drhook-attach-{Guid.NewGuid():N}.txt");

        // Not this host's child on Linux and macOS (finding 87): a shell starts it in the background, says its pid and ends.
        int pid;
        if (OperatingSystem.IsWindows())
        {
            var direct = new ProcessStartInfo(IntegrationTargetPaths.DotnetHost()) { UseShellExecute = false };
            foreach (string a in new[] { "exec", targetDll, "work-once-attached", report }) direct.ArgumentList.Add(a);
            using Process started = Process.Start(direct)!;
            pid = started.Id;
        }
        else
        {
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", IntegrationTargetPaths.DotnetHost(), "exec", targetDll, "work-once-attached", report }) shell.ArgumentList.Add(a);
            using Process started = Process.Start(shell)!;
            pid = int.Parse(started.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            started.WaitForExit();
        }
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report) && new FileInfo(report).Length > 0, TimeSpan.FromSeconds(30)), "the target did not start within 30 s");
            using DebugSession session = DebugSession.AttachHeld(pid, new BoundedAnomalySink(256));
            Assert.AreEqual(StopReason.Attached, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The first stop is the attach's hold.");

            // The target looks for a debugger every 20 ms and works as soon as it sees one: a second is 50 looks.
            Thread.Sleep(1000); // time: room for a fault, a target that works though it is held; the breakpoint before its work, below, would then never be hit
            Assert.AreEqual("waiting", File.ReadAllText(report).Trim(), "The held target has not worked.");

            session.SetBreakpointAtLine(source, marker);
            session.Resume();
            Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "Resumed, it stops at its only work.");
            Assert.AreEqual("waiting", File.ReadAllText(report).Trim(), "It stops before the work.");
        }
        finally
        {
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { }
        }
    }

    [TestMethod]
    public async Task ABreakOfTheTargetsOwn_BeforeTheBreakpoint_IsReported_AndAContinueReachesTheBreakpoint()
    {
        string targetDll = IntegrationTargetPaths.SnapshotTargetDll();
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// WORK_AFTER_BREAK_HERE", StringComparison.Ordinal)) + 1;
        string report = Path.Combine(Path.GetTempPath(), $"drhook-attach-{Guid.NewGuid():N}.txt");

        // Not this host's child on Linux and macOS (finding 87): a shell starts it in the background, says its pid and ends.
        int pid;
        if (OperatingSystem.IsWindows())
        {
            var direct = new ProcessStartInfo(IntegrationTargetPaths.DotnetHost()) { UseShellExecute = false };
            foreach (string a in new[] { "exec", targetDll, "break-once-attached", report }) direct.ArgumentList.Add(a);
            using Process started = Process.Start(direct)!;
            pid = started.Id;
        }
        else
        {
            var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", IntegrationTargetPaths.DotnetHost(), "exec", targetDll, "break-once-attached", report }) shell.ArgumentList.Add(a);
            using Process started = Process.Start(shell)!;
            pid = int.Parse(started.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            started.WaitForExit();
        }
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), Path.Combine(Path.GetTempPath(), $"drhook-test-{Guid.NewGuid():N}.ndjson"));
        var tools = new DrHookTools(supervisor);
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => File.Exists(report) && new FileInfo(report).Length > 0, TimeSpan.FromSeconds(30)), "the target did not start within 30 s");

            string attached = await tools.Attach(pid, "stops first at the target's own Break", source, marker);

            using JsonDocument first = JsonDocument.Parse(attached);
            Assert.AreEqual("debuggerBreak", first.RootElement.GetProperty("stoppedReason").GetString(), $"attached: {attached}");
            StringAssert.Contains(first.RootElement.GetProperty("prompt").GetString(), "drhook_continue", $"attached: {attached}");

            string continued = await tools.Continue("the work after the Break");

            using JsonDocument second = JsonDocument.Parse(continued);
            Assert.AreEqual("breakpoint", second.RootElement.GetProperty("stoppedReason").GetString(), $"continued: {continued}");
        }
        finally
        {
            supervisor.Dispose();
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(report); } catch (IOException) { }
        }
    }
}
