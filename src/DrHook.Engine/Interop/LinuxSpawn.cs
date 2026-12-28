// Linux (glibc) suspended spawn. glibc's posix_spawn has no START_SUSPENDED flag, so the child holds
// ITSELF: the spawn runs `/bin/sh -c 'kill -STOP $$; exec "$0" "$@"' <program> <args...>`. The shell
// stops itself before exec; we wait until /proc reports it stopped (state T), the caller arms
// RegisterForRuntimeStartup, then SIGCONT lets the shell exec the target. exec keeps the pid (and the
// process start time dbgshim keys its startup semaphores on), so the registration made against the
// stopped shell is the target's, and the target runs no instruction of its own before the callback is
// armed — the same guarantee DarwinSpawn gets from POSIX_SPAWN_START_SUSPENDED.
//
// The program the shell execs is the path ProgramLookup found, which always holds a slash, so the shell's exec looks
// nothing up and a missing program is reported before the shell is spawned. Because the shell's exec names the program
// by that path, a program given by a bare name sees the path as its argv[0] (POSIX sh's exec cannot set argv[0] apart from
// the file); on macOS argv[0] is the name as given.
//
// ABI basis — glibc 2.43 <spawn.h>, <bits/types/__sigset_t.h>, <bits/types/struct_sched_param.h>,
// read on zbook (Ubuntu 26.04.1 LTS, x86_64) 2026-10-25; sizes confirmed there with sizeof():
// posix_spawnattr_t = 336 bytes, posix_spawn_file_actions_t = 80 bytes. sigset_t is
// unsigned long[1024 / (8 * sizeof(unsigned long))] = 16 x 8 = 128 bytes on LP64. SIGCONT = 18
// (<bits/signum-arch.h>; 19 is SIGSTOP on Linux).
//
// musl defines these types differently and has not been measured, so a musl system is refused
// rather than spawned with a guessed layout.

using System.Globalization;
using System.Runtime.InteropServices;

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class LinuxSpawn
{
    private const int SIGCONT = 18;

    /// <summary>The shell's self-hold: stop, and once continued, become the target (same pid).</summary>
    private const string HoldThenExec = "kill -STOP $$; exec \"$0\" \"$@\"";

    /// <summary>Upper bound on waiting for the spawned shell to reach its self-stop.</summary>
    private static readonly TimeSpan HoldWait = TimeSpan.FromSeconds(5);

    // How long a shell that did not hold is waited for once it is killed, which is immediate.
    private static readonly TimeSpan EndWait = TimeSpan.FromSeconds(2);

    private const int E_FAIL = unchecked((int)0x80004005);

    /// <summary>glibc <c>posix_spawnattr_t</c>:
    /// <code>
    /// typedef struct {
    ///   short int __flags; pid_t __pgrp; sigset_t __sd; sigset_t __ss;
    ///   struct sched_param __sp; int __policy; int __cgroup; int __pad[15];
    /// } posix_spawnattr_t;
    /// </code></summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SpawnAttr
    {
        public short Flags;
        public int ProcessGroup;
        public fixed ulong DefaultSignals[16];     // sigset_t __sd
        public fixed ulong SignalMask[16];         // sigset_t __ss
        public int SchedPriority;                  // struct sched_param { int sched_priority; }
        public int Policy;
        public int Cgroup;
        public fixed int Pad[15];
    }

    /// <summary>glibc <c>posix_spawn_file_actions_t</c>:
    /// <code>
    /// typedef struct {
    ///   int __allocated; int __used; struct __spawn_action *__actions; int __pad[16];
    /// } posix_spawn_file_actions_t;
    /// </code></summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SpawnFileActions
    {
        public int Allocated;
        public int Used;
        public nint Actions;
        public fixed int Pad[16];
    }

    internal static int SpawnSuspendedRedirected(string file, string[] argv, string? cwd,
        IReadOnlyDictionary<string, string>? env, out int pid, out int stdoutReadFd, out int stderrReadFd)
    {
        if (LinuxLibc.IsMusl)
            throw new PlatformNotSupportedException(
                "DrHook launch on musl libc is not supported yet: musl's posix_spawn types have not been " +
                "measured, and the spawn will not run on a guessed layout. Attach works on musl.");

        // /bin/sh -c '<hold>' <program> <args...> — the script sees the program as $0 and its args as $@.
        string[] shellArgv = new string[argv.Length + 3];
        shellArgv[0] = "/bin/sh";
        shellArgv[1] = "-c";
        shellArgv[2] = HoldThenExec;
        shellArgv[3] = file;
        for (int i = 1; i < argv.Length; i++) shellArgv[i + 3] = argv[i];

        SpawnAttr attr;
        SpawnFileActions fileActions;
        int rc = PosixSpawn.SpawnRedirected(&attr, &fileActions, spawnFlags: 0,
            "/bin/sh", shellArgv, cwd, env, out pid, out stdoutReadFd, out stderrReadFd);
        if (rc != 0) return rc;

        if (WhyNotHeld(pid, HoldWait) is { } whyNot)
        {
            // End the shell, read how it ended and what it wrote, and reap it: nothing else will.
            Task<TargetExit> ended = ProcessLifetime.ObserveEnd(pid);
            PosixSpawn.Kill(pid);
            TargetExit? exit = ended.Wait(EndWait) ? ended.Result : null;
            var failed = new LaunchFailedException("hold before the start", E_FAIL, whyNot, pid, exit,
                PosixSpawn.ReadAvailable(stdoutReadFd, LaunchFailedException.OutputBytes), PosixSpawn.ReadAvailable(stderrReadFd, LaunchFailedException.OutputBytes));
            if (exit is not null) PosixSignals.ReapChild(pid);
            PosixSpawn.Close(stdoutReadFd);
            PosixSpawn.Close(stderrReadFd);
            throw failed;
        }
        return 0;
    }

    internal static void Continue(int pid) => PosixSpawn.kill(pid, SIGCONT);

    /// <summary>Poll <c>/proc/&lt;pid&gt;/stat</c> until the process is in state <c>T</c> (stopped by a
    /// signal): null then. Otherwise why it is not held: it ended first, or the wait ran out, which are not the same. Until
    /// 2026-12-28 both came back as error 6, which the system calls "No such device or address".</summary>
    internal static string? WhyNotHeld(int pid, TimeSpan timeout)
    {
        const string Ended = "the shell that holds the program before its start ended before it held; the program was not started";
        string statPath = $"/proc/{pid.ToString(CultureInfo.InvariantCulture)}/stat";
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            char state;
            try
            {
                // "pid (comm) state ..." — comm may contain spaces and ')', so read after the LAST ')'.
                string stat = File.ReadAllText(statPath);
                state = stat[stat.LastIndexOf(')') + 2];
            }
            catch (IOException) { return Ended; }                  // gone
            catch (UnauthorizedAccessException ex) { return $"the shell that holds the program before its start could not be read: {ex.Message}; the program was not started"; }
            if (state == 'T') return null;
            if (state is 'Z' or 'X') return Ended;
            Thread.Sleep(5);
        }
        return $"the shell that holds the program before its start had not stopped itself within {timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s, and was ended; the program was not started";
    }
}
