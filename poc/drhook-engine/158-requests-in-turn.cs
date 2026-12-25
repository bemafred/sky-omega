#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj

// Probe 158 — do DrHook's own diagnostics requests, from two processes at once, leave a Windows target reachable?
//
// Why: on Windows two overlapping requests can silence a .NET process's diagnostics for good (finding 157). DrHook asks from
// two processes: drhook-mcp (snapshots) and a session's worker (the monitor). Its requests now take turns (RequestTurn).
//
// What: two client processes at once open and close sessions of GC events on one sleeping target, over and over. Two kinds,
// each with a new target of its own, at the same time:
// - "plain" (control): with the diagnostics library alone, no turns.
// - "drhook": with GcMonitor, as a worker does, and in the second client a StackInspector snapshot now and then, as drhook-mcp does.
//
// Hypothesis: the plain target falls silent, the drhook target never does. Falsified by a drhook target that is silent. A
// plain target that never falls silent shows nothing about the turns: then the run was too short for this machine.
//
// Arguments: [seconds] (default 50). Windows is where it says something; elsewhere both should go on. Run from anywhere.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using SkyOmega.DrHook.Engine.Diagnostics;
using SkyOmega.DrHook.Engine.Monitoring;

if (args is ["target"]) { Console.WriteLine("up"); Console.ReadLine(); return 0; }
if (args is ["client", var kind, var pidText, var secondsText, var which])
{
    int pid = int.Parse(pidText, CultureInfo.InvariantCulture);
    var ran = Stopwatch.StartNew();
    int rounds = 0, snapshots = 0;
    while (ran.Elapsed.TotalSeconds < int.Parse(secondsText, CultureInfo.InvariantCulture))
    {
        try
        {
            if (kind == "plain")
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using EventPipeSession session = await new DiagnosticsClient(pid).StartEventPipeSessionAsync(
                    [new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1)], false, 64, limit.Token);
                Task read = session.EventStream.CopyToAsync(Stream.Null);
                await session.StopAsync(limit.Token);
                await read;
            }
            else if (which == "2" && rounds % 50 == 49)
            {
                await new StackInspector().CaptureAsync(pid, 100, "a sleeping target", CancellationToken.None);
                snapshots++;
            }
            else
            {
                using GcMonitor? monitor = GcMonitor.TryOpen(pid, TimeSpan.FromSeconds(10), out string? whyNot);
                if (monitor is null) throw new TimeoutException(whyNot);
            }
            rounds++;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"SILENT after {rounds} rounds, {ran.Elapsed.TotalSeconds:F0} s: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }
    Console.WriteLine($"{rounds} rounds, {snapshots} of them snapshots, all answered");
    return 0;
}

int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 50;
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {Environment.ProcessorCount} cores");
bool[] silent = await Task.WhenAll(new[] { "plain", "drhook" }.SelectMany(k => new[] { "Minor", "LatestMajor" }.Select(async forward =>
{
    using Process target = Start(forward, "target");
    await target.StandardOutput.ReadLineAsync();
    using Process one = Start("Minor", "client", k, $"{target.Id}", $"{seconds}", "1");
    using Process two = Start("Minor", "client", k, $"{target.Id}", $"{seconds}", "2");
    string[] said = await Task.WhenAll(one.StandardOutput.ReadToEndAsync(), two.StandardOutput.ReadToEndAsync());
    string after;
    using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
    {
        // Is the target there for one that asks when the others have gone?
        try
        {
            using EventPipeSession session = await new DiagnosticsClient(target.Id).StartEventPipeSessionAsync(
                [new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, 0x1)], false, 64, limit.Token);
            after = "answers";
            _ = session.EventStream.CopyToAsync(Stream.Null);
            await session.StopAsync(limit.Token);
        }
        catch (Exception ex) { after = $"SILENT ({ex.GetType().Name})"; }
    }
    Console.WriteLine($"RESULT {k}, target rolls {forward}: first client: {said[0].Trim()} | second client: {said[1].Trim()} | afterwards it {after}");
    target.StandardInput.WriteLine();
    if (!target.WaitForExit(5_000)) { Console.WriteLine("  the target did not end by itself in 5 s; killed"); target.Kill(); }
    return k == "drhook" && (after != "answers" || said.Any(s => !s.Contains("all answered")));
})));
return silent.Any(s => s) ? 1 : 0;

static Process Start(string rollForward, params string[] arguments)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet") { start.ArgumentList.Add("exec"); start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]); }
    foreach (string argument in arguments) start.ArgumentList.Add(argument);
    start.Environment["DOTNET_ROLL_FORWARD"] = rollForward;
    return Process.Start(start)!;
}
