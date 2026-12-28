// Shared spawn + PID-extraction for integration targets.
//
// MTP: spawn target.exe with `--debug` — MTP prints "Process Id: NNNN" + blocks
// until Debugger.IsAttached.
// VSTest: spawn `dotnet test` with VSTEST_HOST_DEBUG=1 — testhost prints
// "Process Id: NNNN" + blocks until debugger attaches.
//
// Both use the same regex. Phase 8 (ADR-008 Increment 4) integration tests all
// reuse this helper to keep spawn + handshake logic in one place.
//
// TOPOLOGY (finding 87 — the dual-reaper race): the debuggee must NOT be a Process.Start child of
// this test host. Once DrHook attaches, the CoreCLR PAL inside the in-process debug components polls
// wait4(pid, WNOHANG) and reaps the target if it is our child; the BCL also tracks every
// Process.Start child and reaps it on SIGCHLD. Two reapers on one pid: when the PAL wins,
// bootstrap.WaitForExit never sees the exit and the runtime later FailFasts the whole test host
// ("Error while reaping child. errno = 10"). So MTP targets run under a shell parent (bash) — the shell is
// the BCL-tracked child, the target is its child (the PAL's wait4 gets ECHILD, harmless), and the
// shell's `wait` makes its exit mirror the target's. VSTest already has this shape: the attached
// testhost is a child of `dotnet test`, not of this host. It also matches production attach, where
// the debuggee is never the debugger's own child.
//
// WINDOWS has neither the reaper race nor process groups: targets are direct Process.Start children, and the
// group's job (killing everything a run started, orphans included) is done by a Job Object the test host itself
// belongs to — see SpawnedProcessJob.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkyOmega.DrHook.Engine.Interop;

namespace DrHook.Engine.IntegrationTests;

internal static class TargetSpawn
{
    /// <summary>Spawn an MTP integration target with --debug. Optionally filters which test
    /// method(s) MTP runs via `--filter FullyQualifiedName~<methodFilter>`. Returns the bootstrap
    /// Process — the bash parent, whose exit mirrors the target's (see TOPOLOGY above); the target
    /// pid comes from <see cref="ExtractPid"/>. Caller is responsible for disposing it (typically via
    /// `using`). The target runs in its own process group, recorded in <see cref="SpawnedProcessGroups"/>
    /// so it is killed even if the test is abandoned at its timeout.</summary>
    public static Process Mtp(string targetExe, string? methodFilter = null) => Mtp([targetExe], methodFilter);

    /// <summary>As <see cref="Mtp(string, string?)"/>, for a target that <paramref name="command"/> starts: its
    /// apphost alone, or a dotnet host and the target's dll (<see cref="IntegrationTargetPaths.DotnetHost"/>,
    /// <see cref="IntegrationTargetPaths.MtpTargetDll"/>). On the macOS runners how the target is started decides what
    /// a caught exception costs under a session (finding 124).</summary>
    public static Process Mtp(IReadOnlyList<string> command, string? methodFilter = null)
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows has no reaping (finding 87 is POSIX wait4), so the target is this host's direct child and
            // its own exit is the bootstrap's. It joins the harness job when it is created (SpawnedProcessJob).
            SpawnedProcessJob.EnsureHostInJob();
            ProcessStartInfo direct = new(command[0])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            for (int i = 1; i < command.Count; i++) direct.ArgumentList.Add(command[i]);
            direct.ArgumentList.Add("--debug");
            if (methodFilter is not null)
            {
                direct.ArgumentList.Add("--filter");
                direct.ArgumentList.Add($"FullyQualifiedName~{methodFilter}");
            }
            return Process.Start(direct)!;
        }

        // `set -m; "$0" "$@" & echo "DRHOOK_PGID $!"; wait $!` — the target runs as the shell's background
        // job (not exec'd, so it is never this host's child) in its own process group, the shell reports that
        // group, and exits with the target's status. Arguments pass positionally, so no quoting of paths or
        // filters. bash, not /bin/sh: dash refuses `set -m` without a terminal (see Vstest below).
        ProcessStartInfo startInfo = new("/bin/bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("set -m; \"$0\" \"$@\" & echo \"DRHOOK_PGID $!\"; wait $!");
        foreach (string part in command) startInfo.ArgumentList.Add(part);
        startInfo.ArgumentList.Add("--debug");
        if (methodFilter is not null)
        {
            startInfo.ArgumentList.Add("--filter");
            startInfo.ArgumentList.Add($"FullyQualifiedName~{methodFilter}");
        }
        Process bootstrap = new() { StartInfo = startInfo };
        bootstrap.Start();
        string? first = bootstrap.StandardOutput.ReadLine();
        Match m = first is null ? Match.Empty : Regex.Match(first, @"^DRHOOK_PGID (\d+)$");
        if (!m.Success)
        {
            try { bootstrap.Kill(entireProcessTree: true); } catch { }
            bootstrap.Dispose();
            throw new InvalidOperationException($"MTP bootstrap did not report its process group (first line: '{first}').");
        }
        SpawnedProcessGroups.Register(int.Parse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture));
        return bootstrap;
    }

    /// <summary>Spawn `dotnet test` against a Legacy VSTest target with VSTEST_HOST_DEBUG=1, as a job in its OWN
    /// process group. Optionally filters which test method(s) VSTest runs via
    /// `--filter "FullyQualifiedName~<methodFilter>"`. The caller owns the returned <see cref="VstestRun"/> and must
    /// dispose it (typically via `using`) — disposal SIGKILLs the whole group.
    ///
    /// FINDING 90 — why a process group, not <c>Kill(entireProcessTree)</c>: during a run vstest.console can launch a
    /// SECOND testhost, which inherits VSTEST_HOST_DEBUG=1 and parks forever waiting for a debugger nobody attaches.
    /// vstest.console then exits, the waiting testhost is reparented to launchd, and the bootstrap's process TREE no
    /// longer contains it — so the tree kill missed it (~3–4 orphans per suite run, 346 / 17 GB RSS over one day).
    /// A process group survives reparenting (observed: the orphans kept their original pgid), so a group kill reaches
    /// every process the run started. `set -m` gives the background job its own group (pgid = its pid).
    ///
    /// That needs BASH, not /bin/sh: on Ubuntu /bin/sh is dash, which refuses `set -m` without a terminal
    /// ("can't access tty; job control turned off") and leaves the job in the CALLER's group — the group kill
    /// then hits a pgid that does not exist and every VSTest run leaks its tree (observed on zbook, 18 orphans
    /// after one pass). bash gives the job its own group with or without a terminal, on macOS and Linux.
    ///
    /// FINDING 91 — the `Process Id:` line <see cref="ExtractPid"/> parses is printed by vstest.console when it
    /// LAUNCHES the testhost, before the testhost reaches its VSTEST_HOST_DEBUG hold. An attach that lands first makes
    /// the hold return immediately (Debugger.IsAttached) with no Break — so never wait on that Break as the first
    /// stop; force one (Pause).
    ///
    /// RUNNER ISOLATION — the repo-root global.json selects Microsoft.Testing.Platform, under which `dotnet test`
    /// refuses a VSTest project. The target's folder carries its own global.json (SDK pin only, no test runner), and
    /// `dotnet` resolves global.json from the WORKING DIRECTORY — so the run starts in the target's folder, where
    /// `dotnet test` is the legacy VSTest runner this target exists to exercise.</summary>
    public static VstestRun Vstest(string targetProject, string? methodFilter = null)
    {
        if (OperatingSystem.IsWindows())
        {
            // `dotnet test` is this host's direct child; it, vstest.console and every testhost join the harness
            // job when created, including a testhost later orphaned while waiting for a debugger (finding 90).
            SpawnedProcessJob.EnsureHostInJob();
            ProcessStartInfo direct = new("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(targetProject)!,
                Environment = { ["VSTEST_HOST_DEBUG"] = "1" },
            };
            direct.ArgumentList.Add("test");
            direct.ArgumentList.Add(targetProject);
            direct.ArgumentList.Add("-c");
            direct.ArgumentList.Add(new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name);
            direct.ArgumentList.Add("--no-build");
            direct.ArgumentList.Add("--nologo");
            if (methodFilter is not null)
            {
                direct.ArgumentList.Add("--filter");
                direct.ArgumentList.Add($"FullyQualifiedName~{methodFilter}");
            }
            return new VstestRun(Process.Start(direct)!, processGroup: 0); // no process group on Windows: the job holds the run
        }

        ProcessStartInfo startInfo = new("/bin/bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(targetProject)!,
            Environment = { ["VSTEST_HOST_DEBUG"] = "1" },
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("set -m; dotnet \"$@\" & echo \"DRHOOK_PGID $!\"; wait $!");
        startInfo.ArgumentList.Add("sh"); // $0
        startInfo.ArgumentList.Add("test");
        startInfo.ArgumentList.Add(targetProject);
        // The target is a build dependency of this test project (ProjectReference), so it is built in the test's
        // own configuration — read it off the test's bin path (.../bin/<config>/<tfm>/), never assume one.
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name);
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("--nologo");
        if (methodFilter is not null)
        {
            startInfo.ArgumentList.Add("--filter");
            startInfo.ArgumentList.Add($"FullyQualifiedName~{methodFilter}");
        }
        Process shell = Process.Start(startInfo)!;
        string? first = shell.StandardOutput.ReadLine();
        Match m = first is null ? Match.Empty : Regex.Match(first, @"^DRHOOK_PGID (\d+)$");
        if (!m.Success)
        {
            try { shell.Kill(entireProcessTree: true); } catch { }
            shell.Dispose();
            throw new InvalidOperationException($"VSTest bootstrap did not report its process group (first line: '{first}').");
        }
        int processGroup = int.Parse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
        SpawnedProcessGroups.Register(processGroup);
        return new VstestRun(shell, processGroup);
    }

    /// <summary>Whether the MTP target ends by itself after the session's end, which the caller asserts. It is given a minute: how fast
    /// it ends is the machine's, not DrHook's, and one that a detach left held (finding 118) does not end in a minute either. One
    /// that needed more than 5 s is written out. Until 2026-12-25 it was given 5 s, and on a Windows x64 runner a target failed that ended
    /// by itself after 9.6 s, with code 0 (CI run 51739719170).</summary>
    public static bool EndsByItself(Process target)
    {
        var clock = Stopwatch.StartNew();
        if (target.WaitForExit(5000)) return true;
        double cpu = 0;
        try { cpu = target.TotalProcessorTime.TotalSeconds; } catch (InvalidOperationException) { /* it has just ended */ }
        bool ended = target.WaitForExit(55_000);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"The target had not ended 5 s after the session's end, {cpu:F1} s of CPU used. ") + (ended
            ? string.Create(CultureInfo.InvariantCulture, $"LATE: it ended by itself after {clock.Elapsed.TotalSeconds:F1} s, with code {target.ExitCode}.")
            : string.Create(CultureInfo.InvariantCulture, $"HELD: it had not ended after {clock.Elapsed.TotalSeconds:F1} s, {target.TotalProcessorTime.TotalSeconds:F1} s of CPU used.")));
        return ended;
    }

    /// <summary>Extract the target PID from stdout. Both MTP and VSTest print "Process Id: NNNN". Each line of stdout goes
    /// to <paramref name="printed"/> as well.</summary>
    public static int ExtractPid(Process bootstrap, TimeSpan timeout, Action<string>? printed = null)
    {
        int pid = -1;
        ManualResetEventSlim ready = new(false);
        // The readers are taken here, on the caller's thread, while the Process is alive. Each thread then reads only
        // its reader, and ends when the stream ends or is closed under it: the test disposes the Process when it is
        // done, and an exception on one of these threads ended the whole test host (SIGABRT, 2 of 20 loaded runs on
        // macbook, 2026-11-16, ObjectDisposedException from Process.StandardError). Under load a thread can start
        // after the test has already finished.
        StreamReader stdout = bootstrap.StandardOutput;
        StreamReader stderr = bootstrap.StandardError;
        Thread reader = new(() =>
        {
            try
            {
                string? line;
                while ((line = stdout.ReadLine()) is not null)
                {
                    printed?.Invoke(line);
                    Match m = Regex.Match(line, @"Process Id:\s*(\d+)");
                    if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPid))
                    {
                        Volatile.Write(ref pid, parsedPid);
                        ready.Set();
                    }
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or IOException) { /* the test has disposed the Process */ }
        }) { IsBackground = true, Name = "target-stdout" };
        reader.Start();
        Thread errDrain = new(() =>
        {
            try { while (stderr.ReadLine() is not null) { } }
            catch (Exception ex) when (ex is ObjectDisposedException or IOException) { /* the test has disposed the Process */ }
        })
        { IsBackground = true, Name = "target-stderr" };
        errDrain.Start();

        Assert.IsTrue(ready.Wait(timeout),
            $"Target did not print 'Process Id: NNNN' within {timeout.TotalSeconds}s — runner handshake failed.");
        return Volatile.Read(ref pid);
    }
}

/// <summary>A `dotnet test` run started by <see cref="TargetSpawn.Vstest"/>: the <see cref="Shell"/> whose exit mirrors
/// `dotnet test`'s (read its stdout with <see cref="TargetSpawn.ExtractPid"/>, wait on it for natural exit), and the
/// <see cref="ProcessGroup"/> holding every process the run started — including a testhost orphaned to launchd while
/// waiting for a debugger (finding 90). <see cref="KillGroup"/> / <see cref="Dispose"/> SIGKILL the whole group.
/// On Windows <see cref="Shell"/> is the `dotnet test` process itself, <see cref="ProcessGroup"/> is 0, and the run's
/// processes are the members of <see cref="SpawnedProcessJob"/>.</summary>
internal sealed class VstestRun : IDisposable
{
    private const int SIGKILL = 9;

    public VstestRun(Process shell, int processGroup)
    {
        Shell = shell;
        ProcessGroup = processGroup;
    }

    public Process Shell { get; }
    public int ProcessGroup { get; }

    private readonly ConcurrentQueue<string> _printed = new();

    /// <summary>The testhost's pid, as `dotnet test` prints it. What it prints from then on is kept for
    /// <see cref="EndsByItself"/>.</summary>
    public int ExtractPid(TimeSpan timeout) => TargetSpawn.ExtractPid(Shell, timeout,
        line => _printed.Enqueue($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  | {line}"));

    /// <summary>Whether `dotnet test` ends by itself, which the caller asserts. It is given a minute: how fast it ends is the
    /// SDK's and the machine's, not DrHook's. When it has not ended in 10 s, the run's processes and what it has printed are
    /// written out, so that a run that is slow and one that waits for something can be told apart: on a macOS x64 runner two
    /// runs had not ended 10 s after the dispose, and nothing said why (CI run 51199686876, the first with SDK 11).</summary>
    public bool EndsByItself()
    {
        var clock = Stopwatch.StartNew();
        if (Shell.WaitForExit(10_000)) return true;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"dotnet test has not ended {clock.Elapsed.TotalSeconds:F1} s after the session's end. The run's processes:"));
        Console.WriteLine(Processes());
        Console.WriteLine($"What it has printed:{Environment.NewLine}{string.Join(Environment.NewLine, _printed)}");
        bool ended = Shell.WaitForExit(50_000);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(ended ? "It ended by itself" : "It had not ended")} after {clock.Elapsed.TotalSeconds:F1} s."));
        if (!ended) Console.WriteLine(Processes());
        return ended;
    }

    private string Processes()
    {
        if (OperatingSystem.IsWindows())
            return string.Join(Environment.NewLine, SpawnedProcessJob.Members().Select(pid =>
            {
                try { using Process p = Process.GetProcessById(pid); return string.Create(CultureInfo.InvariantCulture, $"{pid} {p.ProcessName} cpu {p.TotalProcessorTime.TotalSeconds:F1} s"); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return $"{pid} gone"; }
            }));
        ProcessStartInfo ps = new("/bin/ps") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string a in new[] { "-A", "-o", "pgid=,pid=,ppid=,stat=,etime=,time=,args=" }) ps.ArgumentList.Add(a);
        using Process listing = Process.Start(ps)!;
        string all = listing.StandardOutput.ReadToEnd();
        listing.WaitForExit();
        return string.Join(Environment.NewLine, all.Split('\n').Where(
            line => line.TrimStart().StartsWith($"{ProcessGroup.ToString(CultureInfo.InvariantCulture)} ", StringComparison.Ordinal)));
    }

    /// <summary>SIGKILL every process in the run's group. Idempotent — an emptied group yields ESRCH, ignored.</summary>
    public void KillGroup()
    {
        if (OperatingSystem.IsWindows()) { SpawnedProcessJob.KillAllButHost(); return; }
        _ = kill(-ProcessGroup, SIGKILL);
    }

    public void Dispose()
    {
        KillGroup();
        try { if (!Shell.HasExited) Shell.Kill(); } catch { }
        Shell.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);
}

/// <summary>Every process group the harness started, killed at the end of the run. A test's own `using` cleanup
/// does not run when MSTest abandons it at its timeout (testconfig.json): the test thread is left behind and the
/// target it spawned — an MTP target with `--debug` or a VSTest testhost under VSTEST_HOST_DEBUG, both waiting for
/// a debugger forever — would outlive the run (observed: an abandoned VSTest test left vstest.console + testhost
/// running). [AssemblyCleanup] still runs after an abandoned test, so it reaps them. A group already gone yields
/// ESRCH, ignored.</summary>
[TestClass]
public static class SpawnedProcessGroups
{
    private const int SIGKILL = 9;
    private static readonly object s_lock = new();
    private static readonly List<int> s_groups = new();

    internal static void Register(int processGroup)
    {
        lock (s_lock) s_groups.Add(processGroup);
    }

    // The runtime files that were in the temporary directory before this run: an earlier program's, not this run's to delete.
    private static readonly HashSet<string> s_filesBefore = new();

    [AssemblyInitialize]
    public static void ReadTheRuntimeFilesThatAreThere(TestContext _)
    {
        if (OperatingSystem.IsWindows()) return; // named pipes there, which end with their process
        s_filesBefore.UnionWith(Directory.EnumerateFileSystemEntries(Path.GetTempPath(), "dotnet-diagnostic-*"));
        s_filesBefore.UnionWith(Directory.EnumerateFileSystemEntries(Path.GetTempPath(), "clr-debug-pipe-*"));
    }

    [AssemblyCleanup]
    public static void KillAll()
    {
        if (OperatingSystem.IsWindows()) { SpawnedProcessJob.KillAllButHost(); return; }
        int[] groups;
        lock (s_lock) { groups = s_groups.ToArray(); s_groups.Clear(); }
        foreach (int group in groups)
            _ = kill(-group, SIGKILL);

        // The tests end their programs by signals, and a .NET program that a signal ends leaves its diagnostic socket and the
        // debugger's pipes behind (finding 147: 65 files a run on omega). Those that came during the run are deleted here, each
        // once no running process has both the PID and the start time in its name. A program killed just above has 5 s to end.
        var waited = Stopwatch.StartNew();
        foreach (int group in groups)
            while (kill(-group, 0) == 0 && waited.ElapsedMilliseconds < 5000) Thread.Sleep(20); // time: asks again
        foreach (string file in Directory.EnumerateFileSystemEntries(Path.GetTempPath(), "dotnet-diagnostic-*")
                     .Concat(Directory.EnumerateFileSystemEntries(Path.GetTempPath(), "clr-debug-pipe-*"))
                     .Where(f => !s_filesBefore.Contains(f)).ToArray())
        {
            Match name = Regex.Match(Path.GetFileName(file), @"^(?:dotnet-diagnostic|clr-debug-pipe)-(\d+)-(\d+)-");
            if (!name.Success) continue;
            int pid = int.Parse(name.Groups[1].Value, CultureInfo.InvariantCulture);
            long key = long.Parse(name.Groups[2].Value, CultureInfo.InvariantCulture);
            if (ProcessLifetime.StartOf(pid) is not null && ProcessLifetime.DisambiguationKeyOf(pid) == key) continue;
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a file left, not a failed test */ }
        }
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);
}

/// <summary>The Windows counterpart of <see cref="SpawnedProcessGroups"/>: a Job Object this test host belongs to, so
/// every process the harness starts, and every process those start, is a member from the moment it is created.
///
/// Why the host joins, rather than each target being assigned: a process assigned after <see cref="Process.Start()"/>
/// can already have started children that escape the job, which would make the group a race against the clock. A
/// child inherits its parent's job inside CreateProcess, so with the host in the job there is no window. The job is
/// KILL_ON_JOB_CLOSE and only this host holds its handle, so when the host exits for any reason, including a crash,
/// every process left in the job is killed: the safety net that [AssemblyCleanup] alone cannot give.
///
/// <see cref="KillAllButHost"/> ends a run by killing every member except this host. That is exactly the run's
/// processes because the assembly is [DoNotParallelize]: one test, so one run, at a time.</summary>
internal static class SpawnedProcessJob
{
    private const int JobObjectBasicProcessIdList = 3;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const int MaxListedProcesses = 1024;

    private static readonly object s_lock = new();
    private static nint s_job;

    /// <summary>Create the job and put this host in it, once. Throws if Windows refuses either step: a harness
    /// that cannot contain its processes must not start any.</summary>
    public static void EnsureHostInJob()
    {
        lock (s_lock)
        {
            if (s_job != 0) return;
            nint job = CreateJobObjectW(0, null);
            if (job == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject failed.");

            JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = default;
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject(KILL_ON_JOB_CLOSE) failed.");
            if (!AssignProcessToJobObject(job, GetCurrentProcess()))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AssignProcessToJobObject(test host) failed.");
            s_job = job;
        }
    }

    /// <summary>The process ids in the job, this host's among them; none before the first spawn.</summary>
    public static IReadOnlyList<int> Members()
    {
        nint job;
        lock (s_lock) job = s_job;
        if (job == 0) return [];

        int headerBytes = 2 * sizeof(uint);
        int bufferBytes = headerBytes + MaxListedProcesses * nint.Size;
        nint buffer = Marshal.AllocHGlobal(bufferBytes);
        try
        {
            if (!QueryInformationJobObject(job, JobObjectBasicProcessIdList, buffer, (uint)bufferBytes, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "QueryInformationJobObject(process list) failed.");
            int[] members = new int[Marshal.ReadInt32(buffer, sizeof(uint))];
            for (int i = 0; i < members.Length; i++) members[i] = (int)Marshal.ReadIntPtr(buffer, headerBytes + i * nint.Size);
            return members;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Kill every process in the job except this host. A no-op before the first spawn.</summary>
    public static void KillAllButHost()
    {
        foreach (int pid in Members())
        {
            if (pid == Environment.ProcessId) continue;
            try
            {
                using Process member = Process.GetProcessById(pid);
                member.Kill();
                member.WaitForExit(5000);
            }
            catch (ArgumentException) { }          // already exited
            catch (InvalidOperationException) { }  // exited between lookup and kill
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(nint job, int infoClass, nint info, uint length, out uint returned);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
}
