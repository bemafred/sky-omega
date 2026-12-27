// Layer 1 — INTEGRATION TEST of the harness itself (Windows): SpawnedProcessJob contains orphans.
//
// Finding 90's shape: during a VSTest run vstest.console can start a second testhost that waits for a debugger forever,
// then exit, orphaning it. A kill of the run's process TREE misses an orphan, because its parent is gone. On POSIX the
// harness kills the run's process group instead; on Windows every spawned process belongs to the harness Job Object
// from its creation, and KillAllButHost kills the job's members.
//
// The test builds the orphan on purpose: cmd starts ping (a grandchild of this host), cmd is killed alone, and ping —
// now parentless — must still be ended by KillAllButHost.

using System;
using System.Diagnostics;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DrHook.Engine.IntegrationTests;

[TestClass]
public sealed class SpawnedProcessJobTest
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void OrphanedGrandchild_IsKilledWithTheJob()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("SpawnedProcessJob is the Windows harness; POSIX uses process groups (SpawnedProcessGroups).");

        SpawnedProcessJob.EnsureHostInJob();
        using Process cmd = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 600 127.0.0.1") { UseShellExecute = false, RedirectStandardOutput = true })!;

        // Sync on the target: ping has written a line, so it runs. A ping that can only be seen may still be in the making, and then it ends with
        // cmd (0xC000010A, STATUS_PROCESS_IS_TERMINATING): on omega-windows always when cmd was killed within 2 ms of ping being seen (240 rounds),
        // and never from 10 ms on, nor after ping's first line (320). Until 2026-12-27 this test took ping as soon as it could be seen, which fits
        // its failures in CI runs 51182817927 and 52130317683.
        // Read here, not by events: then WaitForExit below would wait for the end of the output too, and ping holds it open.
        string? line;
        do line = cmd.StandardOutput.ReadLine();
        while (line is not null && !line.Contains("127.0.0.1"));

        // The ping in this host's job: another program may run one too.
        Process ping = Process.GetProcessesByName("PING").Single(p => SpawnedProcessJob.Members().Contains(p.Id));
        using (ping)
        {
            cmd.Kill(entireProcessTree: false);
            cmd.WaitForExit();
            Assert.IsFalse(ping.HasExited, "ping exited with cmd; the orphan this test needs was not created.");

            SpawnedProcessJob.KillAllButHost();

            Assert.IsTrue(ping.WaitForExit(10_000), "The orphaned grandchild survived KillAllButHost: it is not in the job.");
        }
    }
}
