// Layer 1 — INTEGRATION TEST: a launch whose runtime never answers the debugger is made once more, and told.
//
// About one launch in 1,200 never gives its first stop, in a process that debugs one session after another (finding 125): the runtime starts, and its debugger's first
// message is lost. No test can bring that about, so the runtime is kept from answering in another way: the target is frozen while dbgshim holds its runtime, just before the
// debugger attaches. Until 2026-12-23 the launch's caller waited for a stop that did not come, and had to launch again itself.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class LaunchRepeatedTest
{
    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(nint process);

    [TestMethod]
    public void ALaunchThatIsNotAnswered_IsMadeOnceMore_AndTheFirstTargetIsEnded()
    {
        string source = IntegrationTargetPaths.SnapshotTargetSource();
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
        var launched = new List<(int Pid, long? Start)>();
        var anomalies = new BoundedAnomalySink(64);
        var clock = Stopwatch.StartNew();
        using DebugSession session = DebugSession.Launch(IntegrationTargetPaths.DotnetHost(), new[] { IntegrationTargetPaths.SnapshotTargetDll() }, workingDirectory: null, sink: anomalies,
            entryModule: "DrHookSnapshotTarget", whileRuntimeHeld: pid =>
            {
                launched.Add((pid, ProcessLifetime.StartOf(pid)));
                if (launched.Count > 1) return;
                if (OperatingSystem.IsWindows()) { using Process target = Process.GetProcessById(pid); Assert.AreEqual(0, NtSuspendProcess(target.Handle), "The target is frozen."); }
                else Assert.AreEqual(0, PosixSignals.Kill(pid, OperatingSystem.IsMacOS() ? 17 : 19), "The target is frozen."); // SIGSTOP
            });

        Assert.AreEqual(2, launched.Count, $"The program is launched twice; it took {clock.Elapsed}.");
        Assert.AreEqual(launched[1].Pid, session.ProcessId, "The session is the second launch's.");
        Assert.AreEqual(launched[0].Pid, session.UnansweredLaunch, "It says which launch was not answered.");
        Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(30), $"The first is given 10 s; it took {clock.Elapsed}.");
        if (launched[0].Start is long start) Assert.AreEqual(true, ProcessLifetime.HasEnded(launched[0].Pid, start), "The first target is ended.");
        else Assert.IsFalse(Process.GetProcesses().Any(p => p.Id == launched[0].Pid), "The first target is ended.");

        Assert.AreEqual(StopReason.EntryModuleLoaded, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "The second launch works: its first stop is the entry-module hold.");
        session.SetBreakpointAtLine(source, marker);
        session.Resume();
        Assert.AreEqual(StopReason.Breakpoint, session.WaitForStop(TimeSpan.FromSeconds(20))?.Reason, "And it runs to its breakpoint.");
        EngineAnomaly told = anomalies.Drain().Anomalies.Single();
        Assert.AreEqual(AnomalyKind.LaunchRepeated, told.Kind, "It is told, and nothing else went wrong.");
    }
}
