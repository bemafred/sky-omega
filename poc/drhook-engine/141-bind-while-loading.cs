#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Worker/DrHook.Worker.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 141 — is a breakpoint lost that is set in a running target just as its module loads?
//
// Why: DrHook audit 2026-12-15, item 20. DebugSession's breakpoint lists and its cache of PDB readers have no lock. The
// comment beside them says why none is needed: the caller sets breakpoints only while the pump is parked at a stop, and the
// pump binds them only while the caller waits. Since 2026-12-15 drhook-worker watches a running target between requests,
// so a drhook_break_source can run while the pump handles a LoadModule. SetBreakpointAtLine first looks for the file in
// the loaded modules, and then, not finding it, adds the breakpoint to the pending list. A module that loads between the
// two is not in what it looked through, and its LoadModule finds no pending breakpoint. The walk through the modules is no
// safer: mscordbi ends every such enumeration at the next Continue, which the pump makes after each LoadModule.
//
// What: <modules> small assemblies, each from a source file of its own, are compiled into a temporary directory. The target
// is launched through drhook-worker's own session, and runs watched after a drhook_continue that does not wait. For each
// module in turn the driver tells the target to load it and call its method, lists the breakpoints over and over for 0 to 3 ms, as a
// view's picture or drhook_break_list does, and sets a logpoint in the module's file, as drhook_break_source does. It
// watches the target between the requests, on the same thread, as the worker does. Once the target has called the
// method, the breakpoint is one of:
//   bound    a loaded module has it;
//   lost     still pending, though its module is loaded: nothing will bind it. The same breakpoint set again says whether
//            there was code to bind to;
//   refused  drhook_break_source answered an error, for a line that has code.
// "threw" counts the calls that threw. Anomalies the session raises are printed. A crash of the debugger is this process's
// end, with no RESULT line.
//
// Hypothesis: some are lost, and the driver sometimes crashes. Falsified by neither, over a thousand modules.
//
// Arguments: <modules> <runs> <the target's dll>. Run from poc/drhook-engine; build the target first
// (dotnet build 141-bind-while-loading-target.cs). Exit code 0: every breakpoint was bound; 1: not.

using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Worker;

int modules = int.Parse(args[0], CultureInfo.InvariantCulture);
int runs = int.Parse(args[1], CultureInfo.InvariantCulture);
string dll = Path.GetFullPath(args[2]);
string targetSource = Path.GetFullPath("141-bind-while-loading-target.cs");
int ready = Array.FindIndex(File.ReadAllLines(targetSource), l => l.Contains("// RUNS_FROM_HERE", StringComparison.Ordinal)) + 1;
const int RunLine = 5;
string dotnetHost = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(
    Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()))))!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, .NET {Environment.Version}, {Environment.ProcessorCount} cores; {runs} runs of {modules} modules");

string directory = Directory.CreateTempSubdirectory("probe141-").FullName;
MetadataReference[] references = [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];
for (int i = 1; i <= modules; i++)
{
    string name = $"M{i:D4}";
    string file = Path.Combine(directory, name + ".cs");
    string text = $"public static class {name}\n{{\n    public static int Run(int n)\n    {{\n        return n + 1;\n    }}\n}}\n";
    File.WriteAllText(file, text, Encoding.UTF8);
    CSharpCompilation compilation = CSharpCompilation.Create(name,
        [CSharpSyntaxTree.ParseText(SourceText.From(text, Encoding.UTF8), path: file)], references,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));
    using FileStream pe = File.Create(Path.Combine(directory, name + ".dll")), pdb = File.Create(Path.Combine(directory, name + ".pdb"));
    EmitResult emitted = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb, pdbFilePath: Path.Combine(directory, name + ".pdb")));
    if (!emitted.Success) { Console.WriteLine(string.Join("\n", emitted.Diagnostics)); return 2; }
}

var random = new Random(141);
int bound = 0, lost = 0, lostButBindable = 0, refused = 0, threw = 0, anomalous = 0, logged = 0;
for (int run = 1; run <= runs; run++)
{
    string file = Path.Combine(directory, $"shared-{run}");
    File.WriteAllBytes(file, new byte[4096]);
    using MemoryMappedFile shared = MemoryMappedFile.CreateFromFile(
        new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite), null, 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
    using MemoryMappedViewAccessor said = shared.CreateViewAccessor();
    var anomalies = new BoundedAnomalySink(256);
    var logs = new BoundedLogSink(4096);
    var setTimes = new List<double>();
    using var session = new EngineSteppingSession(new CompositeEventSink(anomalies, logs));
    string launch = await session.LaunchAsync(dotnetHost, ["exec", dll, directory, modules.ToString(CultureInfo.InvariantCulture), file],
        cwd: null, targetSource, ready, hypothesis: "stops before the first module", env: null, CancellationToken.None);
    if ((string?)JsonNode.Parse(launch)!["stoppedReason"] != "breakpoint") { Console.WriteLine($"run {run}: {launch}"); return 2; }
    await session.ContinueAsync("loads the modules", waitForBreakpoint: false, CancellationToken.None);
    for (int i = 1; i <= modules; i++)
    {
        string source = Path.Combine(directory, $"M{i:D4}.cs");
        double listMs = random.NextDouble() * 3;
        said.Write(0, i);
        var clock = Stopwatch.StartNew();
        try { while (clock.Elapsed.TotalMilliseconds < listMs) session.ListBreakpoints(); }
        catch (Exception ex) { threw++; Console.WriteLine($"run {run} module {i}: the list threw {ex.GetType().Name}: {ex.Message}"); }
        string set = "{}";
        clock.Restart();
        try { set = await session.SetBreakpointAsync(source, RunLine, condition: null, hitCount: null, logMessage: "n={n}", suspend: "none", CancellationToken.None); }
        catch (Exception ex) { threw++; Console.WriteLine($"run {run} module {i}: the set threw {ex.GetType().Name}: {ex.Message}"); }
        setTimes.Add(clock.Elapsed.TotalMilliseconds);

        clock.Restart();
        while (said.ReadInt32(4) < i && clock.Elapsed < TimeSpan.FromSeconds(30)) session.WatchWhileRunning(TimeSpan.FromMilliseconds(20));
        if (said.ReadInt32(4) < i) { anomalous++; Console.WriteLine($"run {run} module {i}: the target did not call the method within 30 s; the set: {set}"); break; }
        if ((int?)JsonNode.Parse(set)!["id"] is not { } id) { refused++; Console.WriteLine($"run {run} module {i}: {set}"); continue; }
        if (!JsonNode.Parse(session.ListBreakpoints())!["pending"]!.AsArray().Any(b => (int)b!["id"]! == id)) { bound++; continue; }
        lost++;
        string again = await session.SetBreakpointAsync(source, RunLine, null, null, "n={n}", "none", CancellationToken.None);
        if ((string?)JsonNode.Parse(again)!["status"] == "added") lostButBindable++;
    }
    said.Write(0, modules + 1);
    string end = await session.ContinueAsync("ends by itself", waitForBreakpoint: true, CancellationToken.None);
    if ((string?)JsonNode.Parse(end)!["stoppedReason"] != "processExited") { anomalous++; Console.WriteLine($"run {run}: the target did not end by itself: {end}"); }
    logged += logs.Drain().Records.Count;
    foreach (EngineAnomaly a in anomalies.Drain().Anomalies) { anomalous++; Console.WriteLine($"run {run}: {a.Kind} {a.Operation}: {a.Observed}"); }
    setTimes.Sort();
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"run {run}: bound {bound}, lost {lost} ({lostButBindable} bound when set again), refused {refused}, threw {threw}, anomalies {anomalous}, logged {logged} so far; a set took {setTimes[setTimes.Count / 2]:F1} ms (median), {setTimes[^1]:F1} ms at most"));
}
Directory.Delete(directory, recursive: true);
int result = lost + refused + threw + anomalous == 0 ? 0 : 1;
Console.WriteLine($"RESULT({result}): {bound} bound, {lost} lost, {refused} refused, {threw} threw, {anomalous} anomalies, {logged} logged");
return result;
