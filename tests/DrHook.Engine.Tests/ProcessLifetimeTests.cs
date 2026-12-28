// Whether a process has ended, by PID and start time (ProcessLifetime, the fact behind DebugSession.TargetHasExited).
// CI-safe: the child is spawned with PosixSpawn, as DebugSession.Launch spawns a target, so the BCL does not track it
// and nothing reaps it until the test does: between its death and the reap it is a zombie, the state in which
// Process.HasExited reported a dead target as running (probe 106, 2026-11-07).

using System.Diagnostics;
using SkyOmega.DrHook.Engine.Interop;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

public sealed class ProcessLifetimeTests
{
    [Fact]
    public void AChildThatDied_HasEnded_WhileAZombie_AndAfterItIsReaped_ThoughProcessHasExitedSaysRunning()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no zombies; ProcessLifetime answers null there.");

        int rc = PosixSpawn.SpawnSuspendedRedirected("/bin/sleep", ["/bin/sleep", "30"], cwd: null, env: null,
            out int pid, out int stdoutFd, out int stderrFd);
        Assert.Equal(0, rc);
        bool reaped = false;
        try
        {
            PosixSpawn.Continue(pid);
            long? start = ProcessLifetime.StartOf(pid);
            Assert.NotNull(start);
            Assert.False(ProcessLifetime.HasEnded(pid, start.Value));

            using Process held = Process.GetProcessById(pid);   // how DebugSession holds a target
            PosixSpawn.Kill(pid);
            var waited = Stopwatch.StartNew();
            while (ProcessLifetime.HasEnded(pid, start.Value) != true && waited.ElapsedMilliseconds < 5000) Thread.Sleep(10); // time: asks again

            Assert.True(ProcessLifetime.HasEnded(pid, start.Value));
            Assert.Null(ProcessLifetime.StartOf(pid));
            Assert.Equal(0, PosixSpawn.kill(pid, 0));             // still a zombie: nothing has reaped it
            Assert.False(held.HasExited);                         // the defect: a dead, unreaped target reads as running

            PosixSignals.ReapChild(pid);
            reaped = true;
            Assert.True(ProcessLifetime.HasEnded(pid, start.Value));
        }
        finally
        {
            if (!reaped) { PosixSpawn.Kill(pid); PosixSignals.ReapChild(pid); }
            PosixSpawn.Close(stdoutFd);
            PosixSpawn.Close(stderrFd);
        }
    }

    [Fact]
    public void ARunningProcess_HasNotEnded_ButAnotherStartUnderItsPid_Has()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no zombies; ProcessLifetime answers null there.");

        long? start = ProcessLifetime.StartOf(Environment.ProcessId);

        Assert.NotNull(start);
        Assert.False(ProcessLifetime.HasEnded(Environment.ProcessId, start.Value));
        Assert.True(ProcessLifetime.HasEnded(Environment.ProcessId, start.Value + 1));   // a reused PID is another process
    }

    // How a child ended, read without reaping it (WaitForChildEnd, behind DebugSession.TargetExitWithin). mscordbi's
    // PAL reaps a child of the debugger when it sees the exit (finding 87), so the read must leave the child to it.
    [Fact]
    public void AChildThatExited_ReadsAsItsExitCode_AndIsLeftForItsReaper()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "waitid is POSIX; Windows reads the exit code from a handle.");

        int rc = PosixSpawn.SpawnSuspendedRedirected("/bin/sh", ["/bin/sh", "-c", "exit 3"], cwd: null, env: null,
            out int pid, out int stdoutFd, out int stderrFd);
        Assert.Equal(0, rc);
        bool reaped = false;
        try
        {
            PosixSpawn.Continue(pid);

            TargetExit exit = ProcessLifetime.WaitForChildEnd(pid);

            Assert.Equal(TargetExit.Exited(3), exit);
            Assert.Equal("exited with code 3", exit.Description);
            Assert.Equal(0, PosixSpawn.kill(pid, 0));             // still a zombie: the read did not reap it
            PosixSignals.ReapChild(pid);
            reaped = true;
            TargetExit afterReap = ProcessLifetime.WaitForChildEnd(pid);
            Assert.Equal(TargetExitKind.Unknown, afterReap.Kind);
            Assert.Equal("another reaper collected its exit status before DrHook read it", afterReap.WhyUnknown);
        }
        finally
        {
            if (!reaped) PosixSignals.ReapChild(pid);
            PosixSpawn.Close(stdoutFd);
            PosixSpawn.Close(stderrFd);
        }
    }

    // A launch starts the exit watch at the spawn, while the child is held. On macOS a child held by
    // POSIX_SPAWN_START_SUSPENDED reads as CLD_STOPPED to waitid(WEXITED | WNOWAIT) at once, though WSTOPPED was not asked
    // for (C probe, 2026-11-07); the watch must wait through the hold, and through a later stop, for the end.
    [Fact]
    public async Task AChildWatchedWhileHeld_ReadsAsItsExitCode_NotAsTheHold()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX spawn; Windows reads the exit code from a handle.");

        int rc = PosixSpawn.SpawnSuspendedRedirected("/bin/sh", ["/bin/sh", "-c", "sleep 0.3; exit 3"], cwd: null, env: null,
            out int pid, out int stdoutFd, out int stderrFd);
        Assert.Equal(0, rc);
        try
        {
            Task<TargetExit> ended = Task.Run(() => ProcessLifetime.WaitForChildEnd(pid), TestContext.Current.CancellationToken);
            await Task.Delay(100, TestContext.Current.CancellationToken); // time: room for a fault, a watch that takes the hold for the end; no program can say that it waits in waitid
            if (ended.IsCompleted) Assert.Fail($"the watch ended during the hold: {await ended}");

            PosixSpawn.Continue(pid);

            TargetExit exit = await ended.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(TargetExit.Exited(3), exit);
        }
        finally
        {
            // Released before the reap, so a failed assertion during the hold cannot leave waitpid waiting on a held
            // child forever (it did, 2026-11-07); the child then ends by itself.
            PosixSpawn.Continue(pid);
            PosixSignals.ReapChild(pid);
            PosixSpawn.Close(stdoutFd);
            PosixSpawn.Close(stderrFd);
        }
    }

    [Fact]
    public void AChildThatWasKilled_ReadsAsTheSignalThatKilledIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "waitid is POSIX; Windows has no signals.");

        int rc = PosixSpawn.SpawnSuspendedRedirected("/bin/sleep", ["/bin/sleep", "30"], cwd: null, env: null,
            out int pid, out int stdoutFd, out int stderrFd);
        Assert.Equal(0, rc);
        try
        {
            PosixSpawn.Continue(pid);
            PosixSpawn.Kill(pid);

            TargetExit exit = ProcessLifetime.WaitForChildEnd(pid);

            Assert.Equal(TargetExit.Killed(9, coreDumped: false), exit);
            Assert.Equal("SIGKILL", exit.SignalName);
            Assert.Equal("was killed by signal 9 (SIGKILL)", exit.Description);
        }
        finally
        {
            PosixSignals.ReapChild(pid);
            PosixSpawn.Close(stdoutFd);
            PosixSpawn.Close(stderrFd);
        }
    }

    [Fact]
    public void OnWindows_AProcessThatExited_ReadsAsItsExitCode()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");

        using Process child = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 3") { UseShellExecute = false, CreateNoWindow = true })!;
        Microsoft.Win32.SafeHandles.SafeProcessHandle handle = ProcessLifetime.OpenForEnd(child.Id);
        Assert.False(handle.IsInvalid);

        TargetExit exit = ProcessLifetime.WaitForEnd(handle);

        Assert.Equal(TargetExit.Exited(3), exit);
        Assert.True(handle.IsClosed);                            // WaitForEnd closes the handle it was given
    }

    [Fact]
    public void OnWindows_TheAnswerIsTheProcessHandles()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");

        Assert.Null(ProcessLifetime.StartOf(Environment.ProcessId));
        Assert.Null(ProcessLifetime.HasEnded(Environment.ProcessId, 0));
    }
}
