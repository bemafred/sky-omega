#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Worker/DrHook.Worker.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 135 — which targets stop by themselves when drhook_attach attaches, and what does its wait for that stop cost?
//
// Why: AttachAsync waits 5 s for a stop before it asks for a pause, because "most targets break on attach". In 22 of 22
// attaches none did (finding 132). A target that waits for a debugger and then calls Debugger.Break(), as the test hosts
// do, is the one kind known to. And while the attach waits, the target runs with no breakpoint set.
//
// What: the worker's own AttachAsync, as drhook_attach calls it, on 135-attach-first-stop-target.cs in one mode, <runs>
// times, each on a target of its own that is not this process's child (finding 87). Per run: how long the attach took,
// the stop it reported, how many times the target had worked by then, and, after a stop that is not the breakpoint, the
// stops that drhook_continue gives until the breakpoint or the end. Then drhook_detach, and the target's own end.
//
// Hypothesis, for the code of 6ec9166 (a wait of 5 s first):
//   beats              takes 5 s; the breakpoint, after some 200 works that it missed.
//   collects           the same, some of its attaches slowed further by finding 129's stall.
//   idle               takes 8 s; the breakpoint at its only work.
//   holds              MISSES its only work: the target worked during the wait, before a breakpoint was set.
//   holds-then-breaks  takes 1 s; the breakpoint at its only work; the Break is passed over without a word.
// And with the pause asked at once:
//   beats              under 1 s; the breakpoint, with no work missed but those before the attach.
//   collects           the breakpoint in every run, 5 s sooner than before.
//   idle               as before.
//   holds              under 1 s; the breakpoint at its only work.
//   holds-then-breaks  the target's own Break is reported first, and one continue reaches the breakpoint.
//
// Arguments: <mode> <runs>. Run from poc/drhook-engine; build the target first (dotnet build 135-attach-first-stop-target.cs)
// and give its dll as the third argument.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

string mode = args[0];
int runs = int.Parse(args[1], CultureInfo.InvariantCulture);
string dll = Path.GetFullPath(args[2]);
string source = Path.GetFullPath("135-attach-first-stop-target.cs");
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// WORK_HERE", StringComparison.Ordinal)) + 1;
if (marker == 0) { Console.WriteLine($"WORK_HERE not found in {source}"); return 2; }
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"{mode}: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores; breakpoint at line {marker}; {runs} runs");

int atTheWork = 0, missed = 0;
var attachTimes = new List<double>();
for (int run = 1; run <= runs; run++)
{
    string report = Path.Combine(Path.GetTempPath(), $"probe135-{Guid.NewGuid():N}.txt");
    string[] targetArgs = ["exec", dll, mode, report];
    int pid;
    if (OperatingSystem.IsWindows())
    {
        var direct = new ProcessStartInfo(dotnetHost) { UseShellExecute = false };
        foreach (string a in targetArgs) direct.ArgumentList.Add(a);
        using Process p = Process.Start(direct)!;
        pid = p.Id;
    }
    else
    {
        var shell = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (string a in new[] { "-c", "\"$0\" \"$@\" >/dev/null 2>&1 & echo $!", dotnetHost }.Concat(targetArgs)) shell.ArgumentList.Add(a);
        using Process p = Process.Start(shell)!;
        pid = int.Parse(p.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
        p.WaitForExit();
    }
    string[] Reported()
    {
        if (!File.Exists(report)) return [];
        using var shared = new StreamReader(new FileStream(report, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return shared.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
    var waited = Stopwatch.StartNew();
    while (waited.ElapsedMilliseconds < 15_000 && !Reported().Contains("up")) Thread.Sleep(20);
    Thread.Sleep(300);
    int before = Reported().Count(l => l.StartsWith("work ", StringComparison.Ordinal));

    var sink = new Anomalies();
    using var session = new EngineSteppingSession(sink);
    using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var attaching = Stopwatch.StartNew();
    string reply = await session.AttachAsync(pid, source, marker, "stops at the work", bound.Token);
    double attachMs = attaching.Elapsed.TotalMilliseconds;
    int byThen = Reported().Count(l => l.StartsWith("work ", StringComparison.Ordinal));
    attachTimes.Add(attachMs);

    string Stop(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("stoppedReason", out JsonElement reason) ? reason.GetString()!
            : doc.RootElement.TryGetProperty("message", out JsonElement message) ? message.GetString()! : json;
    }
    var stops = new List<string> { Stop(reply) };
    while (stops[^1] is "debuggerBreak" or "pause" && stops.Count < 5)
        stops.Add(Stop(await session.ContinueAsync("the work", true, bound.Token)));
    bool hit = stops[^1] == "breakpoint";
    if (hit) atTheWork++; else missed++;
    string detached = hit ? Stop(await session.DetachAsync("the target runs on", CancellationToken.None)) : "not at the breakpoint, no detach";

    waited.Restart();
    while (waited.ElapsedMilliseconds < 30_000 && !Reported().Contains("end")) Thread.Sleep(50);
    bool ownEnd = Reported().Contains("end");
    if (!ownEnd) { try { using Process target = Process.GetProcessById(pid); target.Kill(); } catch (ArgumentException) { } }
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{mode}, run {run}: attach replied in {attachMs:F0} ms; works before the attach {before}, by the reply {byThen}; stops: {string.Join(" -> ", stops)}; {(hit ? "" : detached + "; ")}{(ownEnd ? "ran to its own end" : "did not end in 30 s; killed")}; anomalies: {(sink.Seen.Count == 0 ? "none" : string.Join(", ", sink.Seen))}"));
    try { File.Delete(report); } catch (IOException) { }
}
Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"{mode}: {atTheWork} of {runs} stopped at the work, {missed} did not; the attach took {attachTimes.Min():F0} to {attachTimes.Max():F0} ms"));
return 0;

sealed class Anomalies : IDebugEventSink
{
    public readonly List<string> Seen = [];
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly anomaly) { lock (Seen) Seen.Add($"{anomaly.Kind}: {anomaly.Observed}"); }
}
