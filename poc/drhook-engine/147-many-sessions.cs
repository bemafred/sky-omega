#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Mcp/DrHook.Mcp.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 147 — what does a long run of sessions leave behind, in drhook-mcp's process and on the machine?
//
// Why: ADR-016's production gate "Resource stability": long sequences of sessions stay within the thread, memory, handle and temporary-file
// budgets. Nothing had measured it. A worker per session gives the debugger's own leaks back to the operating system (finding 125 saw two pipe
// descriptors per session in one process), so what counts is what drhook-mcp keeps, and what the ended processes leave as files.
//
// What: drhook-mcp's own tool class and supervisor, as an MCP client uses them. Sessions follow one another, in turn ended in one of five ways:
//   stop      launch, stop at the breakpoint, drhook_stop
//   exit      launch, clear the breakpoint, and continue to the program's own end
//   kill      launch, drhook_kill
//   detach    attach to a program that runs, stop, drhook_detach; the program is then ended by this probe
//   snapshot  drhook_snapshot of a program that runs, then an attach and a drhook_stop that leaves it; ended by this probe
// After every <every> sessions, and at the start: this process's threads, handles or descriptors, memory and managed heap after a full collection;
// the processes left; the runtime's files in the temporary directory whose process has ended; DrHook's own files there.
//
// Hypothesis: threads, handles and memory level off after the first sessions. The runtime's files are left by programs that were killed, and by no others.
// Falsified by a count that goes on growing with the sessions. (The second half was falsified: a program with no handler for SIGTERM leaves three.)
//
// Arguments: <tests directory with the built targets> [sessions] [every]. Run from poc/drhook-engine after building the integration suite.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Mcp;

string tests = Path.GetFullPath(args[0]);
int sessions = args.Length > 1 ? int.Parse(args[1]) : 1000, every = args.Length > 2 ? int.Parse(args[2]) : 100;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string dll = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot", "bin", "Debug", "net10.0", "DrHookSnapshotTarget.dll");
string source = Path.Combine(tests, "DrHook.Engine.IntegrationTargets.Snapshot", "Program.cs");
string[] lines = File.ReadAllLines(source);
int beat = Array.FindIndex(lines, l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
int exitLine = Array.FindIndex(lines, l => l.Contains("EXIT_HERE", StringComparison.Ordinal)) + 1;
string temp = Path.GetTempPath();
string journal = Path.Combine(temp, $"probe147-{Environment.ProcessId}.ndjson");
using var supervisor = new Supervisor(Path.Combine(tests, "DrHook.Engine.IntegrationTests", "bin", "Debug", "net10.0", "worker"), journal);
var tools = new DrHookTools(supervisor);
string[] ends = ["stop", "exit", "kill", "detach", "snapshot"];
var took = ends.ToDictionary(e => e, _ => new List<double>());
var left = ends.ToDictionary(e => e, _ => 0);
var odd = new List<string>();
var attached = new HashSet<string>(); // the PIDs of the programs this probe starts and ends itself
string[] RuntimeFiles() => OperatingSystem.IsWindows() ? [] : [.. Directory.GetFiles(temp).Where(f => Path.GetFileName(f) is var n && (n.StartsWith("clr-debug-pipe-", StringComparison.Ordinal) || n.StartsWith("dotnet-diagnostic-", StringComparison.Ordinal)))];
HashSet<string> before = [.. RuntimeFiles()];
int drhookFilesBefore = Directory.GetFiles(temp, "drhook*").Length;

Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, this process on .NET {Environment.Version}, DOTNET_ROLL_FORWARD={Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD") ?? "unset"}, {sessions} sessions");
Console.WriteLine($"{"sessions",8} {"threads",8} {"handles",8} {"RSS MB",8} {"heap MB",8} {"workers",8} {"runtime files",14} {"DrHook files",13}");
void Measure(int done)
{
    for (int i = 0; i < 2; i++) { GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true); GC.WaitForPendingFinalizers(); }
    using Process self = Process.GetCurrentProcess();
    int handles = OperatingSystem.IsWindows() ? self.HandleCount : Directory.GetFileSystemEntries(OperatingSystem.IsLinux() ? "/proc/self/fd" : "/dev/fd").Length;
    int workers = Process.GetProcesses().Count(p => { try { return p.ProcessName.Contains("drhook-worker", StringComparison.Ordinal) && p.StartTime > self.StartTime; } catch (Exception) { return false; } });
    Console.WriteLine($"{done,8} {self.Threads.Count,8} {handles,8} {self.WorkingSet64 / 1e6,8:F1} {GC.GetTotalMemory(false) / 1e6,8:F2} {workers,8} {RuntimeFiles().Count(f => !before.Contains(f)),14} {Directory.GetFiles(temp, "drhook*").Length - drhookFilesBefore,13}");
}
Measure(0);
for (int n = 1; n <= sessions; n++)
{
    string end = ends[(n - 1) % ends.Length];
    int files = RuntimeFiles().Length;
    var clock = Stopwatch.StartNew();
    string said = "";
    if (end is "stop" or "exit" or "kill")
    {
        said = await tools.Launch(dotnetHost, end == "exit" ? ["exec", dll, "exit-with", "3"] : ["exec", dll], source, end == "exit" ? exitLine : beat, "stops");
        if (!said.Contains("\"stoppedReason\": \"breakpoint\"")) { odd.Add($"{n} {end} launch: {said.ReplaceLineEndings(" ")}"); continue; }
        if (end == "stop") said = await tools.Stop("ends");
        else if (end == "kill") said = await tools.Kill("ends");
        else said = await tools.Continue("runs to its end");
        if (!said.Contains(end switch { "stop" => "\"status\": \"stopped\"", "kill" => "\"status\": \"killed\"", _ => "\"stoppedReason\": \"processExited\"" })) odd.Add($"{n} {end}: {said.ReplaceLineEndings(" ")}");
    }
    else
    {
        using Process target = Process.Start(new ProcessStartInfo(dotnetHost, ["exec", dll]) { RedirectStandardOutput = true })!;
        target.OutputDataReceived += (_, _) => { };
        target.BeginOutputReadLine();
        attached.Add(target.Id.ToString());
        await Task.Delay(400);
        if (end == "snapshot" && (JsonNode.Parse(await tools.Snapshot(target.Id, "runs", 200, CancellationToken.None))!["message"] is { } trouble)) odd.Add($"{n} snapshot: {trouble}");
        said = await tools.Attach(target.Id, "stops", source, beat);
        if (!said.Contains("\"stoppedReason\": \"breakpoint\"")) odd.Add($"{n} {end} attach: {said.ReplaceLineEndings(" ")}");
        else said = end == "detach" ? await tools.Detach("runs on") : await tools.Stop("runs on");
        await Task.Delay(100);
        if (target.HasExited) odd.Add($"{n} {end}: the attached program had ended: {said.ReplaceLineEndings(" ")}");
        else if (OperatingSystem.IsWindows()) target.Kill();
        else using (Process ask = Process.Start("kill", ["-TERM", target.Id.ToString()])) ask.WaitForExit();
        target.WaitForExit();
    }
    took[end].Add(clock.Elapsed.TotalSeconds);
    left[end] += RuntimeFiles().Length - files;
    JsonNode anomalies = JsonNode.Parse(supervisor.DrainAnomaliesAsJson())!;
    if ((int)anomalies["count"]! != 0) odd.Add($"{n} {end}: anomaly {string.Join("; ", anomalies["anomalies"]!.AsArray().Select(a => $"{a!["kind"]}: {a["observed"]}"))}");
    if (n % every == 0) Measure(n);
}
foreach (string end in ends)
    if (took[end].Count > 0) Console.WriteLine($"{end,-9} {took[end].Count} sessions, median {took[end].Order().ElementAt(took[end].Count / 2):F2} s, longest {took[end].Max():F2} s; runtime files left: {left[end]}");
foreach (string f in RuntimeFiles().Where(f => !before.Contains(f) && Path.GetFileName(f).Split('-') is var part && attached.Contains(part[^3]))) File.Delete(f); // its own programs'
Console.WriteLine($"RESULT {odd.Count} not as expected");
foreach (string o in odd.Take(40)) Console.WriteLine($"  {(o.Length > 400 ? o[..400] : o)}");
foreach (string f in new[] { journal, journal + ".1", journal + ".lock" }) try { File.Delete(f); } catch (IOException) { }
Environment.Exit(0);
