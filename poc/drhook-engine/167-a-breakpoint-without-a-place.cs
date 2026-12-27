#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 167 — is a breakpoint hit each time its statement runs, in a Release build too, and if not, does DrHook say so?
//
// Why: in a Release build some lines were never reached (finding 173), and DrHook had said "added". The runtime binds a breakpoint only where the compiled code has a place
// at that very statement. When it compiles a method in which a breakpoint has none it says so, with ICorDebugManagedCallback::BreakpointSetError, and DrHook dropped that.
// A hot method is compiled several times, and a small one becomes part of its callers, so a breakpoint could also stop being hit in the middle of a run.
//
// What: a target that counts for itself how often the marked statement ran, and the number of hits DrHook counted. For a method compiled after the breakpoint is set and
// before it, for one that becomes hot, one that becomes part of its caller, a statement that optimized code drops, and a loop whose method is exchanged while it runs.
// A Debug build, a Release build, and a Release build with code compiled ahead (ReadyToRun, which the build fetches the compiler for); the last two once more as DrHook
// advises, with DOTNET_JITMinOpts=1 and DOTNET_ReadyToRun=0, and the last with the first of these alone. .NET 11 does not use code compiled ahead for .NET 10.
// Where DrHook names lines that have a place, each of them gets a breakpoint too.
//
// Hypotheses: whenever hits and runs differ, DrHook has said that they can: with the stop BreakpointWithoutPlace, a refusal, or MayBeOptimized where the breakpoint was
// set. And a line it names is hit at each run that follows. Falsified by a case with fewer hits than runs and nothing said, or by a named line with fewer.
//
// The first runs, before the fix, had another hypothesis: that the runtime itself says so in every case. Falsified: of a small method built into its caller it says
// nothing, nor of a method compiled already as long as one version of its code has the place.
//
// Run from poc/drhook-engine.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;

string source = Path.GetFullPath("167-places-target.cs");
if (!File.Exists(source)) { Console.WriteLine($"no target at {source}: run from poc/drhook-engine"); return 2; }

if (args.Length == 0)
{
    string ahead = Path.Combine(Path.GetTempPath(), $"drhook-probe167-{Environment.ProcessId}");
    var dlls = new Dictionary<string, string>();
    foreach ((string build, string[] how) in ((string, string[])[])[("Debug", ["build", source, "-c", "Debug"]), ("Release", ["build", source, "-c", "Release"]),
                 ("Ahead", ["publish", source, "-c", "Release", "-r", RuntimeInformation.RuntimeIdentifier, "--self-contained", "false", "-p:PublishReadyToRun=true", "-o", ahead])])
        using (Process b = Process.Start(new ProcessStartInfo("dotnet", [.. how, "-v:m"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
        {
            string output = b.StandardOutput.ReadToEnd();
            b.WaitForExit();
            string? dll = build == "Ahead" ? Path.Combine(ahead, "167-places-target.dll")
                : output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("-> ") && l.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(l => l[(l.IndexOf("-> ", StringComparison.Ordinal) + 3)..]).FirstOrDefault();
            if (b.ExitCode != 0 || !File.Exists(dll)) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
            dlls[build] = dll;
        }
    // Each in a debugger process of its own, all at once.
    var runs = (from program in ((string Build, string Env)[])[("Debug", ""), ("Release", ""), ("Release", "both"), ("Ahead", ""), ("Ahead", "first"), ("Ahead", "both")]
                from runtime in (string[])["Minor", "LatestMajor"]
                select Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [dlls[program.Build], runtime, program.Build, program.Env]) { RedirectStandardOutput = true, UseShellExecute = false })!).ToList();
    int worst = 0;
    foreach (Process run in runs) { Console.Write(run.StandardOutput.ReadToEnd()); run.WaitForExit(); worst = Math.Max(worst, run.ExitCode); }
    Directory.Delete(ahead, true);
    Console.WriteLine(worst switch { 0 => "RESULT(0): every shortfall was told, and every line named was hit", 1 => "RESULT(1): falsified, see <-", _ => $"RESULT({worst}): not measured" });
    return worst;
}

(string target, string rollForward, string configuration) = (args[0], args[1], $"{args[2]} {args[3]}");
new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(4)); Console.WriteLine("RESULT(3): not done in time"); Console.Out.Flush(); Environment.Exit(3); }) { IsBackground = true }.Start();
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string[] text = File.ReadAllLines(source);
var environment = new Dictionary<string, string> { ["DOTNET_ROLL_FORWARD"] = rollForward };
if (args[3].Length > 0) environment["DOTNET_JITMinOpts"] = "1";
if (args[3] == "both") environment["DOTNET_ReadyToRun"] = "0";
// It counts, and never stops.
var counts = new BreakpointPolicy(HitCount: new HitCountGate(HitCountMode.Equals, int.MaxValue));
int wrong = 0;
string version = "";
foreach ((string name, string mark, bool later) in ((string, string, bool)[])
         [("return", "RETURN", false), ("return-later", "RETURN", true), ("small", "SMALL", false), ("small-later", "SMALL", true), ("hot", "HOT", false), ("unused", "UNUSED", false), ("unused-later", "UNUSED", true), ("loop", "LOOP", false)])
{
    string told = Path.Combine(Path.GetTempPath(), $"drhook-probe167-{Environment.ProcessId}-{name}");
    int id, stops = 0, before = 0;
    bool noted = false;
    StopInfo? stop;
    string whyNot;
    var named = new SortedDictionary<int, int>();
    using DebugSession session = DebugSession.Launch(dotnetHost, ["exec", target, name, told], Path.GetDirectoryName(target), new Quiet(), entryModule: "167-places-target", env: environment);
    if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine($"  {name}: no first stop"); return 2; }
    if (version.Length == 0) version = Regex.Match(session.EnumerateModules().First(m => m.Contains("System.Private.CoreLib", StringComparison.Ordinal)), @"\d+\.\d+\.\d+").Value;
    if (later)
    {
        session.SetBreakpointAtLine(source, Array.FindIndex(text, l => l.Contains("// READY")) + 1);
        session.Resume();
        if (session.WaitForStop(TimeSpan.FromSeconds(60))?.Reason != StopReason.Breakpoint) { Console.WriteLine($"  {name}: never ready"); return 2; }
        session.ClearBreakpoints();
    }
    id = session.SetBreakpointAtLine(source, Array.FindIndex(text, l => l.Contains("// " + mark)) + 1, out whyNot, counts);
    string says = whyNot;
    while (true)
    {
        foreach (string line in Regex.Match(says, @"Lines near it that have one[^:]*: ([\d, ]+)\.").Groups[1].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries))
            named[int.Parse(line)] = session.SetBreakpointAtLine(source, int.Parse(line), counts);
        session.Resume();
        stop = session.WaitForStop(TimeSpan.FromSeconds(90));
        if (stop?.Reason != StopReason.BreakpointWithoutPlace) break;
        stops++;
        before = session.GetBreakpointHits(id);
        says = stop.Detail ?? "";
    }
    if (stop?.Reason != StopReason.ProcessExited) { Console.WriteLine($"  {name}: ended as {stop?.Reason.ToString() ?? "still running"}"); return 2; }
    int hits = session.GetBreakpointHits(id), ran = int.Parse(File.ReadAllText(told));
    File.Delete(told);
    noted = session.ListBreakpoints().FirstOrDefault(b => b.Id == id)?.MayBeOptimized == true;
    bool silent = hits != ran && stops == 0 && id != 0 && !noted, untrue = named.Values.Any(line => session.GetBreakpointHits(line) != ran - before);
    if (silent || untrue) wrong++;
    Console.WriteLine($"  {configuration,-12} .NET {version,-7} {name,-13} ran {ran,5}, hit {hits,5}; " + (id == 0 ? "refused when it was set" : stops > 0 ? $"{stops} stop BreakpointWithoutPlace, after {before} hits" : hits == ran ? "" : "said when it was set: may be optimized") +
        (named.Count > 0 ? $"; lines named, with their hits: {string.Join(", ", named.Select(n => $"{n.Key}: {session.GetBreakpointHits(n.Value)}"))}" : "") + (silent ? "  <- fewer, and nothing said" : untrue ? $"  <- not hit at each of the {ran - before} runs" : ""));
}
return wrong > 0 ? 1 : 0;

sealed class Quiet : IDebugEventSink { public void OnEvent(string name) { } }
