// Native libdbgshim interop — the bridge to ICorDebug. libdbgshim is a native
// runtime-substrate asset (ADR-009 clarification), not a managed dependency; it is loaded
// via NativeLibrary and called through cdecl function pointers. Ported from PoC probes
// 02/06. The attach flow: locate the target's runtime module (finding 88 — the BCL module list, NOT
// dbgshim's EnumerateCLRs); CreateVersionStringFromModule converts that path to the opaque version
// token; CreateDebuggingInterfaceFromVersionEx(CorDebugVersion_4_0) yields IUnknown.

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SkyOmega.DrHook.Engine.Interop;

internal sealed unsafe class DbgShim : IDisposable
{
    private const int CorDebugVersion_4_0 = 4;
    private const int E_INVALIDARG = unchecked((int)0x80070057);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_INSUFFICIENT_BUFFER = unchecked((int)0x8007007A);

    // FINDING 98 — libdbgshim is loaded ONCE per process and never freed. Its embedded PAL registers pthread
    // keys whose destructors live inside the library, and gives every thread that calls into it a value for
    // them. Freeing the library (as Dispose did) leaves those keys registered: when such a thread later exits,
    // glibc calls a destructor in unmapped memory and the whole host dies with SIGSEGV — on Linux x64 and arm64,
    // deterministically (probe 65), and in ~1 of 8 integration runs on omega-ubuntu. A debugger host keeps its
    // debugging shim loaded for its lifetime; so does DrHook.
    private static readonly object s_libLock = new();
    private static nint s_lib;
    private static string? s_libPath;

    private readonly delegate* unmanaged[Cdecl]<uint, char*, char*, uint, uint*, int> _createVersionStringFromModule;
    private readonly delegate* unmanaged[Cdecl]<int, char*, nint*, int> _createDebuggingInterfaceFromVersionEx;
    // Launch path (RegisterForRuntimeStartup flow).
    private readonly delegate* unmanaged[Cdecl]<uint, nint, nint, nint*, int> _registerForRuntimeStartup;
    private readonly delegate* unmanaged[Cdecl]<nint, int> _unregisterForRuntimeStartup;

    private DbgShim(nint lib)
    {
        _createVersionStringFromModule = (delegate* unmanaged[Cdecl]<uint, char*, char*, uint, uint*, int>)NativeLibrary.GetExport(lib, "CreateVersionStringFromModule");
        _createDebuggingInterfaceFromVersionEx = (delegate* unmanaged[Cdecl]<int, char*, nint*, int>)NativeLibrary.GetExport(lib, "CreateDebuggingInterfaceFromVersionEx");
        _registerForRuntimeStartup = (delegate* unmanaged[Cdecl]<uint, nint, nint, nint*, int>)NativeLibrary.GetExport(lib, "RegisterForRuntimeStartup");
        _unregisterForRuntimeStartup = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(lib, "UnregisterForRuntimeStartup");
    }

    /// <summary>Locate and load libdbgshim. Throws if it cannot be found or loaded.</summary>
    public static DbgShim Load()
    {
        lock (s_libLock)
        {
            if (s_lib == 0)
            {
                string? path = Resolve(out string searched);
                if (path is null)
                    throw new DllNotFoundException(
                        "libdbgshim not found. It left the .NET runtime install at .NET 7+; set DBGSHIM_PATH " +
                        "or restore the Microsoft.Diagnostics.DbgShim native-asset NuGet. Searched:\n" + searched);
                s_lib = NativeLibrary.Load(path);
                s_libPath = path;
            }
            return new DbgShim(s_lib);
        }
    }

    /// <summary>Run the attach flow for <paramref name="pid"/> and produce an <c>IUnknown*</c> that QIs to
    /// ICorDebug. Returns the final HRESULT; on success <paramref name="pUnknown"/> is non-zero (the caller owns
    /// the reference).
    ///
    /// FINDING 88 — why not dbgshim's <c>EnumerateCLRs</c>: to detect single-file apps it opens the on-disk file
    /// of EVERY module mapped into the target and parses its Mach-O symbol table, and its reader dereferences a
    /// missing <c>LC_SYMTAB</c> unchecked (guarded only by a debug-build assert). On macOS 27 / Apple M5 every
    /// Metal process maps a GPU-driver shader library (<c>AGXMetalG17X.bundle/…/ds.binary.metallib.g17s-a0</c>)
    /// that is a valid Mach-O with no <c>LC_SYMTAB</c> — so attaching to any Metal GUI app SEGV'd the DEBUGGER
    /// host (dbgshim 9.0 and 10.0 alike). The BCL module list (<see cref="System.Diagnostics.Process.Modules"/>)
    /// finds the runtime module without parsing anything, and <c>CreateVersionStringFromModule</c> parses only
    /// the one file it is handed.
    ///
    /// Resolution: the shared-framework runtime (<c>libcoreclr.dylib</c> / <c>libcoreclr.so</c> / <c>coreclr.dll</c>)
    /// among the target's MAPPED FILES (<see cref="MappedFiles"/>), polled for <see cref="RuntimeModuleWait"/>
    /// (finding 04: a freshly started target may not have loaded it yet). Only when no runtime module appears
    /// within that window is the target treated as a SINGLE-FILE app (runtime embedded in its host) and its main
    /// executable used. The order is load-bearing: on Unix <c>CreateVersionStringFromModule</c> does NOT validate
    /// the module (it calls <c>GetTargetCLRMetrics</c> without the ClrInfo out-param, which is what gates the
    /// single-file check) — it returns a version string for ANY mapped file, and a framework-dependent app host
    /// handed over before its runtime loads yields a bogus token (<c>0x80131C3C</c> at the next step, a clean
    /// failure, never a crash).</summary>
    public int CreateCordbForProcess(int pid, out nint pUnknown)
    {
        pUnknown = 0;

        string? runtimeModule = null;
        DateTime deadline = DateTime.UtcNow + RuntimeModuleWait;
        while ((runtimeModule = MappedFiles.FindByFileName(pid, RuntimeModuleName)) is null && DateTime.UtcNow < deadline)
            Thread.Sleep(100);
        runtimeModule ??= SingleFileHostOf(pid);
        if (runtimeModule is null)
            return E_FAIL;

        string? version = CreateVersionString((uint)pid, runtimeModule);
        if (version is null)
            return E_FAIL;

        nint cordb;
        int hr;
        fixed (char* pVersion = version)
            hr = _createDebuggingInterfaceFromVersionEx(CorDebugVersion_4_0, pVersion, &cordb);
        if (hr < 0 || cordb == 0)
            return hr < 0 ? hr : E_FAIL;

        pUnknown = cordb;
        return 0;
    }

    /// <summary>The major of the .NET runtime that <paramref name="pid"/> has loaded, from the path its runtime module is mapped
    /// from; null when it has loaded none, or one that is not in a shared framework's directory. What a target's runtimeconfig
    /// asks for is not always what it gets: a target that rolls forward runs on a later major (finding 144).</summary>
    internal static int? RuntimeMajorLoadedBy(int pid) =>
        MappedFiles.FindByFileName(pid, RuntimeModuleName) is { } module ? RuntimeConfig.MajorOfRuntimeModule(module) : null;

    /// <summary>Upper bound on waiting for the target's runtime module to be mapped (finding 04's 100 ms x 30).</summary>
    private static readonly TimeSpan RuntimeModuleWait = TimeSpan.FromSeconds(3);

    private static readonly string RuntimeModuleName =
        OperatingSystem.IsWindows() ? "coreclr.dll" :
        OperatingSystem.IsMacOS() ? "libcoreclr.dylib" :
                                    "libcoreclr.so";

    // A single-file app's runtime lives in its main executable. Null if the target is gone.
    private static string? SingleFileHostOf(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.MainModule?.FileName;
        }
        catch (ArgumentException) { return null; }                         // target exited
        catch (InvalidOperationException) { return null; }                 // target exited
        catch (System.ComponentModel.Win32Exception) { return null; }      // main module unreadable
    }

    private string? CreateVersionString(uint pid, string modulePath)
    {
        uint cch = 100;
        fixed (char* pModule = modulePath)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                char[] buf = new char[cch];
                uint needed = 0;
                int hr;
                fixed (char* pBuf = buf)
                    hr = _createVersionStringFromModule(pid, pModule, pBuf, cch, &needed);
                if (hr >= 0)
                {
                    int nul = Array.IndexOf(buf, '\0');
                    return new string(buf, 0, nul < 0 ? buf.Length : nul);
                }
                if (hr == E_INSUFFICIENT_BUFFER && needed > cch)
                {
                    cch = needed;
                    continue;
                }
                return null;
            }
        }
        return null;
    }

    private static string? Resolve(out string searched)
    {
        List<string> tried = new();

        // 1. Explicit override — DBGSHIM_PATH for testing a custom build. No consumer relies
        //    on this for default operation; it's the "ssh into the engine room" knob.
        string? env = Environment.GetEnvironmentVariable("DBGSHIM_PATH");
        if (!string.IsNullOrEmpty(env))
        {
            tried.Add(env + "  (DBGSHIM_PATH)");
            if (File.Exists(env)) { searched = string.Join('\n', tried); return env; }
        }

        string libName =
            OperatingSystem.IsWindows() ? "dbgshim.dll" :
            OperatingSystem.IsMacOS() ? "libdbgshim.dylib" :
                                        "libdbgshim.so";
        // 2. Bundled via per-RID Microsoft.Diagnostics.DbgShim.<rid> package — the package's
        //    native asset deploys to bin/<config>/<tfm>/runtimes/<rid>/native/. PRIMARY path for
        //    production and dev once the engine is referenced as a PackageReference.
        foreach (string rid in CandidateRids())
        {
            string runtimesNative = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", libName);
            tried.Add(runtimesNative + "  (app base — runtimes/<rid>/native)");
            if (File.Exists(runtimesNative)) { searched = string.Join('\n', tried); return runtimesNative; }
        }

        // 3. Bundled directly at AppContext.BaseDirectory — rare layout (some packaging
        //    strategies flatten native assets next to the assembly), kept as a safety net.
        string flat = Path.Combine(AppContext.BaseDirectory, libName);
        tried.Add(flat + "  (app base — flat)");
        if (File.Exists(flat)) { searched = string.Join('\n', tried); return flat; }

        // 4. Pre-.NET-7 runtimes shipped it in the runtime directory (defunct on .NET 7+).
        string runtimeDir = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), libName);
        tried.Add(runtimeDir + "  (runtime dir)");
        if (File.Exists(runtimeDir)) { searched = string.Join('\n', tried); return runtimeDir; }

        // 5. NuGet cache — found if a Microsoft.Diagnostics.DbgShim.<rid> happens to be
        //    restored locally but not deployed (e.g. a naked `dotnet build` against an older
        //    csproj that didn't bundle). Fallback for legacy / external scenarios.
        string? cached = FindInNuGetCache(libName, tried);
        if (cached is not null) { searched = string.Join('\n', tried); return cached; }

        searched = string.Join('\n', tried);
        return null;
    }

    private static string? FindInNuGetCache(string libName, List<string> tried)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string rid in CandidateRids())
        {
            string pkgRoot = Path.Combine(home, ".nuget", "packages", $"microsoft.diagnostics.dbgshim.{rid}");
            tried.Add(pkgRoot + "/*/runtimes/" + rid + "/native/  (nuget cache)");
            if (!Directory.Exists(pkgRoot))
                continue;

            string? best = null;
            foreach (string versionDir in Directory.EnumerateDirectories(pkgRoot))
            {
                string candidate = Path.Combine(versionDir, "runtimes", rid, "native", libName);
                if (File.Exists(candidate) && (best is null || string.CompareOrdinal(versionDir, best) > 0))
                    best = candidate;
            }
            if (best is not null) return best;
        }
        return null;
    }

    /// <summary>The RIDs whose native assets can serve this host, most specific first: the RID the
    /// runtime reports, then the portable RID. They differ on a distro-built .NET — Ubuntu's own SDK
    /// reports <c>ubuntu.26.04-x64</c> — while the DbgShim NuGet ships only portable RIDs
    /// (<c>linux-x64</c>, <c>osx-arm64</c>, …), so probing the reported RID alone finds nothing there.</summary>
    internal static IEnumerable<string> CandidateRids()
    {
        string reported = RuntimeInformation.RuntimeIdentifier;
        yield return reported;
        string portable = PortableRid();
        if (!string.Equals(portable, reported, StringComparison.Ordinal))
            yield return portable;
    }

    /// <summary>This host's portable RID: OS family (<c>win</c> / <c>osx</c> / <c>linux</c> /
    /// <c>linux-musl</c>) plus process architecture.</summary>
    internal static string PortableRid()
    {
        string os =
            OperatingSystem.IsWindows() ? "win" :
            OperatingSystem.IsMacOS() ? "osx" :
            LinuxLibc.IsMusl ? "linux-musl" :
                                "linux";
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            Architecture other => other.ToString().ToLowerInvariant(),
        };
        return os + "-" + arch;
    }

    // How long a failed launch waits for the target's end after ending it (a kill or TerminateProcess is immediate; the
    // exit watch then returns at once), and how long the launch waits for the runtime to start.
    private static readonly TimeSpan FailedTargetExitWait = TimeSpan.FromSeconds(2);

    /// <summary>Windows launch with ISOLATED stdio (ADR-011 D2 on Windows, probe 64). dbgshim's own
    /// <c>CreateProcessForLaunch</c> takes no stdio handles, so its child shared the host's stdin, stdout and
    /// stderr — under an MCP stdio server, the JSON-RPC channel (probe 64 saw the debuggee read the client's
    /// request line). Instead <see cref="WindowsSpawn"/> creates the target SUSPENDED with stdin = NUL and
    /// stdout/stderr = DrHook-owned pipes; <c>RegisterForRuntimeStartup</c> is armed while it is suspended; then
    /// its main thread is resumed. On success <paramref name="child"/> is set and the caller owns it — the pipe read
    /// ends to drain, the handles to dispose; the caller still <c>DebugActiveProcess</c>es to complete the attach.
    /// <paramref name="targetExit"/> is the exit watch, started at the spawn. On failure it throws
    /// <see cref="LaunchFailedException"/> and leaves no process behind.</summary>
    /// <para><paramref name="attachWhileHeld"/> is called on this thread with the <c>ICorDebug</c>, the target's pid and
    /// its exit watch, while dbgshim's startup callback holds the target's runtime (finding 111): dbgshim lets the
    /// runtime continue when the callback returns, and on Windows the runtime does not wait for a debugger after that,
    /// so an attach made later found Main already running. <paramref name="holdRanOut"/> says that the runtime was let go
    /// before it returned (<see cref="StartupHold"/>). If it throws, the target is ended as on any failed launch,
    /// and <paramref name="pUnknown"/> is set, for the caller to release.</para>
    public void LaunchWithDebuggerWindows(string program, IReadOnlyList<string> args, string? workingDirectory,
        IReadOnlyDictionary<string, string>? env, TimeSpan startupTimeout, Action<nint, int, Task<TargetExit>> attachWhileHeld,
        out WindowsSpawnedProcess child, out nint pUnknown, out Task<TargetExit> targetExit, out bool holdRanOut)
    {
        ArgumentNullException.ThrowIfNull(attachWhileHeld);
        pUnknown = 0;
        WindowsSpawnedProcess spawned;
        try { spawned = WindowsSpawn.SpawnSuspendedRedirected(program, args, workingDirectory, env); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            int hr = ex.NativeErrorCode == 0 ? E_FAIL : unchecked((int)(0x80070000u | (uint)ex.NativeErrorCode));
            throw new LaunchFailedException("CreateProcess", hr,
                $"CreateProcess of {program} failed with error {ex.NativeErrorCode} ({ex.Message})",
                processId: null, targetExit: null, stdout: "", stderr: "");
        }
        // The child is suspended: its end is read from now on.
        Task<TargetExit> ended = ProcessLifetime.ObserveEnd(spawned.ProcessId);

        var ctx = new StartupContext { HoldRuntime = true };
        GCHandle handle = GCHandle.Alloc(ctx);
        nint pContext = GCHandle.ToIntPtr(handle);
        nint unregisterToken = 0;
        bool settled = false;   // handed over, or ended and released by FailedAfterSpawn
        try
        {
            nint pCallback = (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, void>)&StartupCallbackThunk;
            int hr = _registerForRuntimeStartup((uint)spawned.ProcessId, pCallback, pContext, &unregisterToken);
            if (hr < 0) throw FailedAfterSpawn("RegisterForRuntimeStartup", hr, $"it returned HRESULT 0x{hr:X8}");

            // Callback armed — release the suspended child. CREATE_SUSPENDED guaranteed the CLR could not have
            // initialized before now, so the runtime-startup callback is not missed.
            WindowsSpawn.Resume(spawned);

            // Whichever comes first: the runtime starting (the callback), or the target ending.
            int first = WaitHandle.WaitAny([ctx.Signaled.WaitHandle, ((IAsyncResult)ended).AsyncWaitHandle], startupTimeout);
            if (!ctx.Signaled.IsSet)
                throw first == WaitHandle.WaitTimeout
                    ? FailedAfterSpawn("runtime startup", E_FAIL, $"the target's runtime did not start within {startupTimeout.TotalSeconds:0} s")
                    : FailedAfterSpawn("runtime startup", E_FAIL, "the target ended before its runtime started");
            if (ctx.HResult < 0)
                throw FailedAfterSpawn("runtime startup", ctx.HResult, $"dbgshim's runtime-startup callback reported HRESULT 0x{ctx.HResult:X8}");

            // The runtime is held in the callback: attach now, then let it go (finally).
            pUnknown = ctx.PCordb;
            attachWhileHeld(ctx.PCordb, spawned.ProcessId, ended);
            child = spawned;
            targetExit = ended;
            settled = true;
        }
        finally
        {
            // Release the held callback BEFORE unregistering: dbgshim's Unregister waits for its startup thread, which
            // waits here. After Unregister returns, that thread has left the callback, so the events can be disposed.
            ctx.Released.Set();
            if (unregisterToken != 0) _unregisterForRuntimeStartup(unregisterToken);
            handle.Free();
            ctx.Signaled.Dispose();
            ctx.Released.Dispose();
            if (!settled)
            {
                // An unexpected exception: end and release the child as before.
                WindowsSpawn.Terminate(spawned);
                spawned.StdoutRead.Dispose();
                spawned.StderrRead.Dispose();
                spawned.Dispose();
            }
        }
        holdRanOut = ctx.HoldRanOut; // the startup thread has left the callback (Unregister waited for it), so this is settled

        // No debugger is attached and no session will own the child: end it if it still runs, read how it ended and
        // what it wrote, and release its handles.
        LaunchFailedException FailedAfterSpawn(string step, int hr, string reason)
        {
            if (!ended.IsCompleted) WindowsSpawn.Terminate(spawned);
            TargetExit? exit = ended.Wait(FailedTargetExitWait) ? ended.Result : null;
            string stdout = WindowsSpawn.ReadAvailable(spawned.StdoutRead, LaunchFailedException.OutputBytes);
            string stderr = WindowsSpawn.ReadAvailable(spawned.StderrRead, LaunchFailedException.OutputBytes);
            spawned.StdoutRead.Dispose();
            spawned.StderrRead.Dispose();
            spawned.Dispose();
            settled = true;
            return new LaunchFailedException(step, hr, reason, spawned.ProcessId, exit, stdout, stderr);
        }
    }

    /// <summary>POSIX launch with ISOLATED stdio (ADR-011 D2 / finding 75). Unlike dbgshim's own
    /// <c>CreateProcessForLaunch</c> — which takes no stdio handles, so its child shares the debugger
    /// process's stdin/stdout/stderr — this posix_spawnp's the
    /// target SUSPENDED with stdout/stderr redirected to DrHook-owned pipes, arms
    /// <c>RegisterForRuntimeStartup</c>, then <c>SIGCONT</c>s it. The launched debuggee's console
    /// output therefore cannot reach the parent's fds, which under an MCP stdio server are the
    /// JSON-RPC channel. On success <paramref name="pid"/> + <paramref name="pUnknown"/> are set and
    /// the caller owns draining/closing <paramref name="stdoutFd"/> + <paramref name="stderrFd"/>;
    /// the caller still <c>DebugActiveProcess</c>es to complete the attach (same as the other paths).
    /// <paramref name="targetExit"/> is the exit watch, started at the spawn while the child is held, so it is in place
    /// before any reaper. On failure it throws <see cref="LaunchFailedException"/> and leaves no process behind: the
    /// child is ended if it still runs, and reaped.</summary>
    /// <para><paramref name="whileRuntimeHeld"/>, when given, is called on this thread with the target's pid while dbgshim's
    /// startup callback holds the target's runtime: its diagnostics server is up, and neither a debugger nor managed code
    /// runs yet (probe 131). The runtime goes on when it returns.</para>
    public void LaunchWithDebuggerPosix(string program, IReadOnlyList<string> args, string? workingDirectory,
        IReadOnlyDictionary<string, string>? env, TimeSpan startupTimeout, Action<int>? whileRuntimeHeld, out uint pid, out nint pUnknown, out int stdoutFd, out int stderrFd,
        out Task<TargetExit> targetExit)
    {
        pid = 0;
        pUnknown = 0;
        stdoutFd = -1;
        stderrFd = -1;

        // Found before anything is spawned, so a program that cannot run is reported with the OS's error for it, the
        // same on macOS and Linux (ProgramLookup), not as whatever holds the child on the way to it.
        if (!ProgramLookup.TryFind(program, workingDirectory, Environment.GetEnvironmentVariable("PATH"), out string file, out string whyNot))
            throw new LaunchFailedException("program lookup", E_FAIL, whyNot, processId: null, targetExit: null, stdout: "", stderr: "");

        string[] argv = new string[args.Count + 1];
        argv[0] = program;
        for (int i = 0; i < args.Count; i++) argv[i + 1] = args[i];

        int spawnRc = PosixSpawn.SpawnSuspendedRedirected(file, argv, workingDirectory, env, out int childPid, out int oFd, out int eFd);
        if (spawnRc != 0)
        {
            int errno = Math.Abs(spawnRc);
            throw new LaunchFailedException("posix_spawn", E_FAIL,
                $"posix_spawn of {file} failed with errno {errno} ({Marshal.GetPInvokeErrorMessage(errno)})",
                processId: null, targetExit: null, stdout: "", stderr: "");
        }
        pid = (uint)childPid;
        // The child is held: its end is read from now on, before the debugger's PAL can reap it.
        Task<TargetExit> ended = ProcessLifetime.ObserveEnd(childPid);
        long? started = ProcessLifetime.StartOf(childPid);

        var ctx = new StartupContext { HoldRuntime = whileRuntimeHeld is not null };
        GCHandle handle = GCHandle.Alloc(ctx);
        nint pContext = GCHandle.ToIntPtr(handle);
        nint unregisterToken = 0;
        try
        {
            nint pCallback = (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, void>)&StartupCallbackThunk;
            int hr = _registerForRuntimeStartup((uint)childPid, pCallback, pContext, &unregisterToken);
            if (hr < 0) throw FailedAfterSpawn("RegisterForRuntimeStartup", hr, $"it returned HRESULT 0x{hr:X8}");

            // Callback armed — release the suspended child. START_SUSPENDED guaranteed the CLR could
            // not have initialized before now, so the runtime-startup callback is not missed.
            PosixSpawn.Continue(childPid);

            // Whichever comes first: the runtime starting (the callback), or the target ending. Before 2026-11-07 the
            // launch waited for the callback alone, the full startup timeout for a target that had exited at once.
            int first = WaitHandle.WaitAny([ctx.Signaled.WaitHandle, ((IAsyncResult)ended).AsyncWaitHandle], startupTimeout);
            if (!ctx.Signaled.IsSet)
                throw first == WaitHandle.WaitTimeout
                    ? FailedAfterSpawn("runtime startup", E_FAIL, $"the target's runtime did not start within {startupTimeout.TotalSeconds:0} s")
                    : FailedAfterSpawn("runtime startup", E_FAIL, "the target ended before its runtime started");
            if (ctx.HResult < 0)
                throw FailedAfterSpawn("runtime startup", ctx.HResult, $"dbgshim's runtime-startup callback reported HRESULT 0x{ctx.HResult:X8}");

            try { whileRuntimeHeld?.Invoke(childPid); }
            catch (Exception ex) { throw FailedAfterSpawn("while the runtime was held", E_FAIL, $"{ex.GetType().Name}: {ex.Message}"); }
            pUnknown = ctx.PCordb;
            stdoutFd = oFd;
            stderrFd = eFd;
            targetExit = ended;
        }
        finally
        {
            // Release the held callback before unregistering, as on Windows.
            ctx.Released.Set();
            if (unregisterToken != 0) _unregisterForRuntimeStartup(unregisterToken);
            handle.Free();
            ctx.Signaled.Dispose();
            ctx.Released.Dispose();
        }

        // No debugger is attached and no session will own the child: end it if it still runs, read how it ended and
        // what it wrote, reap it (nothing else will), and close its pipes.
        LaunchFailedException FailedAfterSpawn(string step, int hr, string reason)
        {
            if (!ended.IsCompleted) PosixSpawn.Kill(childPid);
            TargetExit? exit = ended.Wait(FailedTargetExitWait) ? ended.Result : null;
            string stdout = PosixSpawn.ReadAvailable(oFd, LaunchFailedException.OutputBytes);
            string stderr = PosixSpawn.ReadAvailable(eFd, LaunchFailedException.OutputBytes);
            PosixSignals.ReapChild(childPid);
            if (started is long start) ProcessLifetime.DeleteRuntimeFilesOf(childPid, start);
            PosixSpawn.Close(oFd);
            PosixSpawn.Close(eFd);
            return new LaunchFailedException(step, hr, reason, childPid, exit, stdout, stderr);
        }
    }

    /// <summary>The startup callback parameter — a <c>GCHandle.ToIntPtr</c> of one of these is passed
    /// to <c>RegisterForRuntimeStartup</c>, and the static thunk publishes the result here. Reference
    /// type so the GCHandle keeps it pinned for the dbgshim's native thread to write into.</summary>
    private sealed class StartupContext
    {
        public nint PCordb;
        public int HResult;
        public readonly ManualResetEventSlim Signaled = new(false);

        /// <summary>True: the callback waits for <see cref="Released"/> before it returns, and the target's runtime with it: on
        /// Windows for the attach (finding 111), anywhere for what the caller does while the runtime is held (ADR-019).</summary>
        public bool HoldRuntime;

        /// <summary>Set by the launching thread once it is done with the held runtime, or has given up.</summary>
        public readonly ManualResetEventSlim Released = new(false);

        /// <summary>Set by the callback when it stopped waiting before <see cref="Released"/> was set: the runtime went on.</summary>
        public volatile bool HoldRanOut;
    }

    /// <summary>How long a held startup callback waits for the attach (finding 111). An attach takes milliseconds; the
    /// bound only keeps a launching thread that never signals from holding the target's runtime for ever. Past it the
    /// runtime runs on. On Windows the attach then happens late, as before the hold, and the launch says so; elsewhere the
    /// runtime waits for the attach itself, and nothing is missed.</summary>
    internal static readonly TimeSpan StartupHold = TimeSpan.FromSeconds(15);

    // SUBSTRATE RULE 1 — O(1)-stack thunk (ENG-STK-3, finding 55):
    // Runs on libdbgshim's internal startup thread, whose stack budget we do NOT own. Must
    // stay O(1) stack: GCHandle.FromIntPtr + field writes + Signaled.Set, and (Windows, finding 111) a bounded wait on
    // Released. NO stackalloc, NO recursion, NO synchronous user code: what the hold is for runs on the launching thread.
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void StartupCallbackThunk(nint pCordb, nint parameter, int hr)
    {
        // dbgshim fires this from its internal thread once the runtime has initialized. Recover
        // the context via the GCHandle and signal the waiter.
        if (parameter == 0) return;
        GCHandle h = GCHandle.FromIntPtr(parameter);
        if (h.Target is StartupContext ctx)
        {
            ctx.PCordb = pCordb;
            ctx.HResult = hr;
            ctx.Signaled.Set();
            // FINDING 111: dbgshim lets the runtime continue as soon as this returns (on Windows it sets the runtime's
            // ContinueStartupEvent on the way out). Held here, the runtime waits until the launching thread has attached.
            if (ctx.HoldRuntime && hr >= 0 && !ctx.Released.Wait(StartupHold)) ctx.HoldRanOut = true;
        }
    }

    /// <summary>The path libdbgshim was loaded from in this process, or null before the first <see cref="Load"/>.</summary>
    internal static string? LoadedPath { get { lock (s_libLock) return s_libPath; } }

    /// <summary>Ends this session's use of dbgshim. The library itself stays loaded for the process's lifetime
    /// (finding 98), so there is nothing to free — and no double-<c>dlclose</c> to guard against (finding 54 T7).</summary>
    public void Dispose()
    {
    }
}
