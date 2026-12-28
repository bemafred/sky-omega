#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Mcp/DrHook.Mcp.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 166 — which anomaly came in a session whose every reply was as it should be (GitHub's macOS x64 machine, CI run 52113578212)?
//
// SnapshotAnswerTest launches a target to a breakpoint, has a snapshot refused at the stop, lets the target run, takes a snapshot of it, pauses it and stops. Once, with the
// target on .NET 11, one anomaly was left. The test counted it and did not name it. It took 4.3 s; on omega the same takes 1.9 to 2.7 s, and 240 sessions there, twelve at
// a time, had no anomaly.
//
// Hypothesis: it was TargetStuckAtDispose (TargetLeftRunning since 1.14.0). The target had not ended 2 s after its SIGTERM, and it ended by itself soon after. Then such a session's stop takes more
// than 2 s here too, and the target's own time to its end is told below. Refuted by an anomaly of another kind, or by a target that does not end.
//
// The test's session (`snapshot`) beside the same without the second snapshot (`plain`), each with the target on .NET 10 and on the newest .NET. Told: every anomaly as it
// is recorded, every stop of more than 1 s, and for a target that still runs after its stop when it ended, and on macOS what its threads did meanwhile.
//
// Arguments: <minutes> <at a time>. The snapshot target is to be built.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkyOmega.DrHook.Mcp;

double minutes = double.Parse(args[0], CultureInfo.InvariantCulture);
int atATime = int.Parse(args[1], CultureInfo.InvariantCulture);
string tests = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "tests", "DrHook.Engine.IntegrationTargets.Snapshot"));
string dll = Path.Combine(tests, "bin", "Debug", "net10.0", "DrHookSnapshotTarget.dll"), source = Path.Combine(tests, "Program.cs");
int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("SNAPSHOT_HERE", StringComparison.Ordinal)) + 1;
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores; {minutes} minutes, {atATime} at a time");

var clock = Stopwatch.StartNew();
int next = 0;
var ended = new ConcurrentBag<(string Kind, long Whole, long Stop, string[] Anomalies)>();
await Task.WhenAll(Enumerable.Range(0, atATime).Select(_ => Task.Run(async () =>
{
    while (clock.Elapsed.TotalMinutes < minutes)
    {
        int n = Interlocked.Increment(ref next);
        bool snapshot = n % 2 == 0;
        string roll = n % 4 < 2 ? "Minor" : "LatestMajor";
        string kind = $"{(snapshot ? "snapshot" : "plain")}, {(roll == "Minor" ? ".NET 10" : "newest .NET")}";
        string journal = Path.Combine(Path.GetTempPath(), $"drhook-probe-166-{Guid.NewGuid():N}.ndjson");
        using var supervisor = new Supervisor(Path.Combine(AppContext.BaseDirectory, "worker"), journal);
        var tools = new DrHookTools(supervisor);
        var whole = Stopwatch.StartNew();
        string launch = await tools.Launch("dotnet", ["exec", dll], source, marker, "stops at the beat", env: [$"DOTNET_ROLL_FORWARD={roll}"]);
        JsonElement launched = JsonDocument.Parse(launch).RootElement;
        if (!launched.TryGetProperty("pid", out JsonElement id)) { Console.WriteLine($"session {n} ({kind}): no launch: {launch}"); continue; }
        int pid = id.GetInt32();
        using Process target = Process.GetProcessById(pid);
        if (snapshot) await tools.Snapshot(pid, "refused: the session holds it", 500);
        await tools.BreakClear();
        await tools.Continue("runs on", waitForBreakpoint: false);
        if (snapshot) await tools.Snapshot(pid, "its threads, as it runs", 500); else await Task.Delay(500);
        string paused = await tools.Pause("halts");
        var stopping = Stopwatch.StartNew();
        string stop = await tools.Stop("ends");
        long stopMs = stopping.ElapsedMilliseconds, wholeMs = whole.ElapsedMilliseconds;

        string after = "";
        if (stop.Contains("targetLeftRunning", StringComparison.Ordinal))
        {
            string threads = "";
            if (OperatingSystem.IsMacOS() && !target.HasExited)
                using (Process sample = Process.Start(new ProcessStartInfo("/usr/bin/sample", [pid.ToString(CultureInfo.InvariantCulture), "1", "-mayDie"]) { RedirectStandardOutput = true, RedirectStandardError = true })!)
                {
                    threads = await sample.StandardOutput.ReadToEndAsync();
                    await sample.WaitForExitAsync();
                }
            bool gone = target.WaitForExit(60_000);
            after = $"; the target {(gone ? $"ended {stopping.ElapsedMilliseconds - stopMs} ms after the stop's reply" : "runs still, a minute later: killed")}\n{string.Join('\n', threads.Split('\n').Take(120))}";
            if (!gone) target.Kill();
        }
        string[] anomalies = JsonDocument.Parse(supervisor.DrainAnomaliesAsJson()).RootElement.GetProperty("anomalies").EnumerateArray().Select(a => $"{a.GetProperty("kind")} {a.GetProperty("operation")}: {a.GetProperty("observed")}").ToArray();
        ended.Add((kind, wholeMs, stopMs, anomalies));
        if (anomalies.Length > 0 || stopMs > 1000 || after.Length > 0 || !paused.Contains("\"stoppedReason\": \"pause\"", StringComparison.Ordinal) || !stop.Contains("\"status\": \"stopped\"", StringComparison.Ordinal))
            Console.WriteLine($"session {n} ({kind}) after {clock.Elapsed.TotalSeconds:0} s: {wholeMs} ms in all, its stop {stopMs} ms; anomalies [{string.Join("; ", anomalies)}]{after}\n  pause: {JsonDocument.Parse(paused).RootElement.GetRawText().ReplaceLineEndings(" ")}\n  stop: {JsonDocument.Parse(stop).RootElement.GetRawText().ReplaceLineEndings(" ")}");
        supervisor.Dispose();
        foreach (string file in new[] { journal, journal + ".1", journal + ".lock" })
            try { File.Delete(file); } catch (IOException) { /* best effort */ }
    }
})));

foreach (var group in ended.GroupBy(e => e.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
{
    long[] wholes = group.Select(e => e.Whole).Order().ToArray(), stops = group.Select(e => e.Stop).Order().ToArray();
    Console.WriteLine($"{group.Key}: {group.Count()} sessions, {group.Count(e => e.Anomalies.Length > 0)} with an anomaly; in all {wholes[0]} / {wholes[wholes.Length / 2]} / {wholes[^1]} ms, the stop {stops[0]} / {stops[stops.Length / 2]} / {stops[^1]} ms (min / median / max)");
}
Console.WriteLine($"RESULT: {ended.Count} sessions; {string.Join(", ", ended.SelectMany(e => e.Anomalies).GroupBy(a => a.Split(' ')[0]).Select(g => $"{g.Count()} {g.Key}").DefaultIfEmpty("no anomaly"))}");

static string ThisFile([CallerFilePath] string path = "") => path;
