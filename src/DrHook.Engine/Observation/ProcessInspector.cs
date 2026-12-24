// Observation facade (ADR-006 Phase 1 / Tier 1). .NET-process discovery from the runtime's own
// diagnostic-port publication (Layer 1): on Windows through the substrate-admitted
// Microsoft.Diagnostics.NETCore.Client, on Unix by reading the published sockets' names, PID and
// start time (PublishingProcesses, below); plus System.Diagnostics.Process (BCL) for live metrics. Consumers depend on this facade's
// types, not the NuGet directly — the "thin facade" from ADR-006's Integration section, which
// keeps the admitted dependency at one seam and the surface testable. Managed-assembly
// enumeration via EventPipe (Layer 2 / TraceEvent) is a follow-up; this covers process
// discovery + Tier-1 metrics + native module list (Process.Modules).
//
// DBG-PI-1 (finding 59 follow-up): the listing hung once on macOS, beside a target just detached from. So it has a bound.
// A listing that has not come within it throws: what runs is then not known, which is not the same as nothing running. Until
// 2026-12-24 it was an empty list, and a host whose thread pool was short of threads got one with 14 processes there
// (found by sky-zbook). Whether a PID is alive is System.Diagnostics.Process.HasExited's to say; ProcessInspector answers a
// narrower question (.NET process advertising a diagnostic port).

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.NETCore.Client;
using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine.Observation;

/// <summary>A discovered .NET process available for diagnostic attachment.
/// <see cref="ExecutableDeleted"/> is true when the file the process started from has been deleted or
/// replaced since (a rebuild does this): the process is running an old build, its
/// <see cref="MainModulePath"/> is where that file was, and <see cref="FileVersion"/> is null (finding 93).</summary>
public sealed record DotnetProcess(
    int Pid, string Name, string? MainModulePath, string? FileVersion, bool ExecutableDeleted = false);

/// <summary>A point-in-time snapshot of a process's BCL-observable metrics.</summary>
public sealed record ProcessSnapshot(
    int Pid,
    string Name,
    long WorkingSetBytes,
    long PrivateMemoryBytes,
    int ThreadCount,
    DateTime StartTimeUtc,
    TimeSpan TotalProcessorTime,
    int ModuleCount);

/// <summary>Discovers and inspects .NET processes. Layer-1 discovery is the runtime's published
/// diagnostic port: the admitted <c>DiagnosticsClient</c> on Windows, the sockets' names on Unix;
/// metrics are BCL <see cref="Process"/>.</summary>
public static class ProcessInspector
{
    /// <summary>How long a listing may take (DBG-PI-1, finding 59). Reading the published names took 200 ms among 15,309
    /// files on zbook.</summary>
    public const int DefaultDiscoveryTimeoutMs = 2000;

    /// <summary>OS process ids of .NET processes advertising a diagnostic port
    /// (the runtime's own publication mechanism; on Unix only while the process under the PID is the one
    /// that published the socket).</summary>
    /// <exception cref="TimeoutException">Not listed within <see cref="DefaultDiscoveryTimeoutMs"/>: which run is not known.</exception>
    public static IReadOnlyList<int> ListDotnetProcessIds()
        => GetPublishedProcessesBounded();

    /// <summary>True if <paramref name="pid"/> is a .NET process with a diagnostic port.
    /// Whether a process is alive is <see cref="Process.HasExited"/>'s to say.</summary>
    /// <exception cref="TimeoutException">Not listed within <see cref="DefaultDiscoveryTimeoutMs"/>: it is not known.</exception>
    public static bool IsDotnetProcess(int pid)
        => GetPublishedProcessesBounded().Contains(pid);

    /// <summary>List discovered .NET processes with basic identity. Processes that exit
    /// between discovery and inspection are skipped; a process whose executable was deleted
    /// is kept, with <see cref="DotnetProcess.ExecutableDeleted"/> set.</summary>
    /// <exception cref="TimeoutException">Not listed within <see cref="DefaultDiscoveryTimeoutMs"/>: which run is not known.</exception>
    public static IReadOnlyList<DotnetProcess> ListDotnetProcesses()
    {
        List<DotnetProcess> result = new();
        foreach (int pid in GetPublishedProcessesBounded())
        {
            if (ProcessIdentity.TryRead(pid) is { } id)
                result.Add(new DotnetProcess(id.Pid, id.Name, id.ExecutablePath, id.FileVersion, id.ExecutableDeleted));
        }
        return result;
    }

    /// <summary>Capture a point-in-time metric snapshot of a process.</summary>
    /// <exception cref="ArgumentException">No process with that id is running.</exception>
    public static ProcessSnapshot Snapshot(int pid)
    {
        using Process proc = Process.GetProcessById(pid);
        return new ProcessSnapshot(
            pid,
            proc.ProcessName,
            proc.WorkingSet64,
            proc.PrivateMemorySize64,
            proc.Threads.Count,
            proc.StartTime.ToUniversalTime(),
            proc.TotalProcessorTime,
            proc.Modules.Count);
    }

    // DBG-PI-1: a listing that hangs does not hold its caller. It runs on a thread of its own: on the pool it waited for one,
    // and the bound could run out before it had begun.
    private static List<int> GetPublishedProcessesBounded()
    {
        Task<List<int>> listing = Task.Factory.StartNew(PublishingProcesses, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (Task.WaitAny([listing], DefaultDiscoveryTimeoutMs) < 0)
            throw new TimeoutException($"The .NET processes were not listed within {DefaultDiscoveryTimeoutMs / 1000} s, so which run is not known. Ask again.");
        return listing.GetAwaiter().GetResult();
    }

    // The PIDs of the processes that publish a diagnostic port. Windows publishes the named pipe
    // \\.\pipe\dotnet-diagnostic-<pid>, which ends with its process. Unix publishes the socket
    // <temp>/dotnet-diagnostic-<pid>-<key>-socket, <key> being the process's start time (ProcessLifetime.DisambiguationKeyOf).
    // A process that is killed leaves its socket behind, and once the OS reuses its PID the socket names another process,
    // which need not be .NET. DiagnosticsClient.GetPublishedProcesses gives the PID of every socket, and on 2026-11-23
    // drhook_processes listed three macOS daemons that way, under sockets left five days before they started. So on Unix
    // the sockets are read here, and a PID counts only while the process under it is the one whose start its socket names.
    private static List<int> PublishingProcesses()
    {
        if (OperatingSystem.IsWindows())
            return DiagnosticsClient.GetPublishedProcesses().ToList();

        List<int> pids = new();
        foreach (string socket in Directory.EnumerateFiles(Path.GetTempPath(), "dotnet-diagnostic-*-*-socket"))
        {
            string[] parts = Path.GetFileName(socket).Split('-');   // dotnet, diagnostic, <pid>, <key>, socket
            if (parts.Length == 5
                && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
                && long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out long key)
                && !pids.Contains(pid)
                && ProcessLifetime.DisambiguationKeyOf(pid) == key)
            {
                pids.Add(pid);
            }
        }
        return pids;
    }
}
