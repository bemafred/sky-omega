#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 155 — guards beside a step (ADR-021, items 2 to 4 of what is to be shown before it is built).
//
// Why: a Windows arm64 machine can lose the processor's single-step flag, and with it a step (finding 154). ADR-021 sets
// breakpoints of DrHook's own, guards, at every statement of the current method and of the nearest caller with a PDB.
//
// What: the target is this program itself, walked from its first statement to its last, one session per kind:
//   steps     plain steps: where each one ends is the right answer
//   lost      no step at all: guards are set and the target runs. That is a step whose flag was lost at once
//   guarded   guards and a step: which stop comes first, does HasQueuedCallbacks tell of the other, what does it cost
// each for a step over and a step into. Hits by another thread, and by a deeper frame, are run on from: an
// exception filter runs in a deeper frame of its own method, and a guard there stopped a step into that a plain one passes by.
//
// Hypotheses: a lost step over ends where a plain one does, in every case the target has; HasQueuedCallbacks says that the
// step's own stop is queued whenever the guard came first and the step was not lost. Each difference is printed.
//
// `overlap` instead sets a breakpoint of the user's and a guard at one statement (Overlap, below).
//
// The assembly takes the name of the engine's integration tests to reach the engine's internals; DrHook is not changed.

using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;

if (args is ["target"]) { Target.Run(); return 0; }
if (args is ["target-rounds"]) { Target.Rounds(); return 0; }
if (args is ["overlap"]) { Overlap(step: true); Overlap(step: false); return 0; }

int failures = 0;
// A walk of steps over from the first statement of each method, and one of steps into from the first of them all.
foreach ((string first, bool into) in new[] { ("CASES", false), ("ONE", false), ("FACTORIAL", false), ("SHARED", false), ("ITERATOR", false), ("THROWS", false), ("MANY", false), ("CASES", true) })
{
    Task<List<Stop>>[] walks = [.. new[] { "steps", "lost", "guarded" }.Select(kind => Task.Run(() => Walk(kind, first, into)))];
    Compare($"{first} {(into ? "into" : "over")}, lost", walks[0].Result, walks[1].Result);
    Compare($"{first} {(into ? "into" : "over")}, guarded", walks[0].Result, walks[2].Result);
}
Console.WriteLine($"RESULT {failures} differences on {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
return 0;

// Where a stop from each place ends, against where the plain step from the same place, on the same visit to it, ended.
void Compare(string name, List<Stop> right, List<Stop> seen)
{
    Dictionary<(string, int), string> ends = Ends(right);
    int same = 0, other = 0;
    foreach (var ((place, visit), end) in Ends(seen))
    {
        if (!ends.TryGetValue((place, visit), out string? expected)) continue;
        if (expected == end) { same++; continue; }
        other++; failures++;
        Console.WriteLine($"  {name}: from {place}, visit {visit}: a plain step ends at {expected}, this one at {end}");
    }
    Console.WriteLine($"{name}: {same} as a plain step, {other} not; the walk {(seen[^1].Place == right[^1].Place ? "reached the end" : $"ended at {seen[^1].Place}")}");
}

static Dictionary<(string, int), string> Ends(List<Stop> stops)
{
    var visits = new Dictionary<string, int>();
    var ends = new Dictionary<(string, int), string>();
    for (int i = 0; i + 1 < stops.Count; i++)
        ends[(stops[i].Place, visits[stops[i].Place] = visits.GetValueOrDefault(stops[i].Place) + 1)] = stops[i + 1].Place;
    return ends;
}

static List<Stop> Walk(string kind, string first, bool into)
{
    string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    using DebugSession session = DebugSession.Launch(dotnet, [Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll"), "target"], workingDirectory: null, sink: new Silent(), entryModule: "DrHook.Engine.IntegrationTests");
    var stops = new List<Stop>();
    int foreign = 0, deeper = 0, guardFirst = 0, stepFirst = 0, told = 0, notTold = 0, queuedAfterStep = 0;
    var arming = new List<(double Milliseconds, int Guards)>();
    try
    {
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) throw new InvalidOperationException("no start");
        session.SetBreakpointAtLine(SourcePath(), LineOf("// " + first));
        session.Resume();
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) throw new InvalidOperationException("no first stop");
        session.ClearBreakpoints();
        int thread = session.StoppedThreadId!.Value;
        var clock = Stopwatch.StartNew();
        while (stops.Count < 1200)
        {
            List<FrameInfo> frames = Frames.WalkManagedFrames(Engine.StopThread(session));
            stops.Add(new Stop(Engine.Describe(session, frames)));
            if (stops[^1].Place.Contains("LAST")) break;
            long armed = Stopwatch.GetTimestamp();
            int guards = kind == "steps" ? 0 : Engine.Guard(session, frames);
            if (kind != "steps") arming.Add((Stopwatch.GetElapsedTime(armed).TotalMilliseconds, guards));
            if (kind == "lost") session.Resume(); else if (into) session.StepInto(); else session.StepOver();

            StopInfo? stop;
            while (true)
            {
                stop = session.WaitForStop(TimeSpan.FromSeconds(10));
                if (stop is not { Reason: StopReason.Breakpoint }) break;
                if (session.StoppedThreadId != thread) { foreign++; session.Resume(); continue; }
                if (Frames.WalkManagedFrames(Engine.StopThread(session)).Count > frames.Count) { deeper++; session.Resume(); continue; }
                break;
            }
            if (stop?.Reason is not (StopReason.Breakpoint or StopReason.Step)) { stops.Add(new Stop($"{stop?.Reason.ToString() ?? "NOTHING in 10 s"}")); break; }
            bool queued = Engine.HasQueued(session);
            session.ClearBreakpoints();
            if (kind != "guarded") continue;
            if (stop.Reason == StopReason.Step) { stepFirst++; if (queued) queuedAfterStep++; continue; }
            guardFirst++;
            if (queued) told++; else { notTold++; Console.WriteLine($"  guarded: a guard at {Engine.Describe(session, Frames.WalkManagedFrames(Engine.StopThread(session)))} and no stop queued, from {stops[^1].Place}"); }
            if (queued)
            {
                session.Resume(); // the queued one is delivered, and the target does not run
                StopInfo? own = session.WaitForStop(TimeSpan.FromSeconds(10));
                if (own?.Reason != StopReason.Step) Console.WriteLine($"  guarded: the queued stop was {own?.Reason.ToString() ?? "none"}, from {stops[^1].Place}");
            }
        }
        string cost = arming.Count == 0 ? "" : $"; guards set in {arming.Average(a => a.Milliseconds):F1} ms for {arming.Average(a => a.Guards):F0}, at most {arming.MaxBy(a => a.Guards).Milliseconds:F1} ms for {arming.Max(a => a.Guards)}";
        Console.WriteLine($"{first} {(into ? "into" : "over")}, {kind}: {stops.Count} stops, {clock.Elapsed.TotalMilliseconds / stops.Count:F1} ms each{cost}; hits run on from: {foreign} of another thread, {deeper} deeper"
            + (kind == "guarded" ? $"; the step first {stepFirst} (queued after it {queuedAfterStep}), a guard first {guardFirst}: the step queued {told}, not {notTold}" : ""));
    }
    finally { session.Abandon(); session.Dispose(); }
    return stops;
}

// A user's breakpoint U and a guard G at one statement, in a loop: which stops come, does U stay when G is taken away, and G
// when U is? In rounds 1 to 20 G is set at the statement before and taken away at the stop; in 21 to 30 U is alone; in 31 to 40 U is
// gone and G is set again. `step` steps to the statement, otherwise the target runs to it.
static void Overlap(bool step)
{
    using DebugSession session = DebugSession.Launch(Dotnet(), [Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll"), "target-rounds"], workingDirectory: null, sink: new Silent(), entryModule: "DrHook.Engine.IntegrationTests");
    try
    {
        session.WaitForStop(TimeSpan.FromSeconds(30));
        int before = LineOf("// BEFORE"), at = LineOf("// AT");
        int toStart = session.SetBreakpointAtLine(SourcePath(), before);
        session.Resume();
        session.WaitForStop(TimeSpan.FromSeconds(30));
        session.RemoveBreakpoint(toStart);
        int user = session.SetBreakpointAtLine(SourcePath(), at);
        nint userPointer = Engine.PointerOf(session, user);
        var seen = new SortedDictionary<string, int>();
        for (int round = 1; round <= 40; round++)
        {
            if (round == 31) session.RemoveBreakpoint(user);
            int guard = round is <= 20 or > 30 ? session.SetBreakpointAtLine(SourcePath(), at) : 0;
            nint guardPointer = guard == 0 ? 0 : Engine.PointerOf(session, guard);
            if (step) session.StepOver(); else session.Resume();
            var stops = new List<string>();
            while (true)
            {
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(5));
                stops.Add(stop?.Reason != StopReason.Breakpoint ? $"{stop?.Reason.ToString() ?? "NOTHING"}" : Engine.HitPointer(session) == userPointer ? "U" : Engine.HitPointer(session) == guardPointer ? "G" : "?");
                if (stop is null || !Engine.HasQueued(session)) break;
                session.Resume();
            }
            string line = session.GetStackFrameLocations()[0].Line == at ? "" : $" at line {session.GetStackFrameLocations()[0].Line}";
            string part = round <= 20 ? "U and G" : round <= 30 ? "U alone, after G" : "G, after U";
            string what = $"{part}: {string.Join(" then ", stops)}{line}";
            seen[what] = seen.GetValueOrDefault(what) + 1;
            if (guard != 0) session.RemoveBreakpoint(guard);
            for (int i = 0; i < 6 && session.GetStackFrameLocations()[0].Line != before; i++) { session.StepOver(); session.WaitForStop(TimeSpan.FromSeconds(5)); }
        }
        foreach (var (what, times) in seen) Console.WriteLine($"overlap, {(step ? "step" : "run")}: {what}, {times} times");
    }
    finally { session.Abandon(); session.Dispose(); }
}

static string Dotnet() => Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
static int LineOf(string marker) => Array.FindIndex(File.ReadAllLines(SourcePath()), l => l.TrimEnd().EndsWith(marker, StringComparison.Ordinal)) + 1;
static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

internal readonly record struct Stop(string Place);

// What the probe takes from inside the engine.
internal static unsafe class Engine
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Dictionary<string, MetadataReader> Symbols = new();
    private static object Field(object of, string name) => of.GetType().GetField(name, Any)!.GetValue(of)!;

    public static nint StopThread(DebugSession session) => ((CallbackPump)Field(session, "_pump")).StopThread;

    public static nint HitPointer(DebugSession session) => ((CallbackPump)Field(session, "_pump")).LastBreakpointPointer;

    public static nint PointerOf(DebugSession session, int id)
    {
        foreach (object entry in (System.Collections.IEnumerable)Field(session, "_breakpoints"))
            if (((BreakpointInfo)entry.GetType().GetProperty("Info", Any)!.GetValue(entry)!).Id == id)
                foreach (object place in (System.Collections.IEnumerable)entry.GetType().GetProperty("Places", Any)!.GetValue(entry)!) return (nint)place.GetType().GetProperty("Breakpoint", Any)!.GetValue(place)!;
        throw new InvalidOperationException($"no breakpoint {id}");
    }

    // ICorDebugController::HasQueuedCallbacks, slot 6, for the stop's thread.
    public static bool HasQueued(DebugSession session)
    {
        nint process = (nint)Field(session, "_pProcess");
        int queued;
        int hr = ((delegate* unmanaged[Cdecl]<nint, nint, int*, int>)(*(nint**)process)[6])(process, StopThread(session), &queued);
        return hr < 0 ? throw new InvalidOperationException($"HasQueuedCallbacks 0x{hr:X8}") : queued != 0;
    }

    public static string Describe(DebugSession session, List<FrameInfo> frames)
    {
        FrameLocation top = session.GetStackFrameLocations()[0];
        string text = top is { File: { } file, Line: int line } ? File.ReadLines(file).ElementAt(line - 1).Trim() : "";
        if (text.Length > 60) text = text[..60];
        SequencePoint[] points = frames.Count == 0 ? [] : Statements(frames[0]);
        string within = points.Any(p => p.Offset == frames[0].IlOffset) ? "" : " (inside it)";
        return $"[{frames.Count}] {top.Line} IL {(frames.Count == 0 ? -1 : frames[0].IlOffset)} {text}{within}";
    }

    // A breakpoint at every statement of the frame's method and of the nearest caller with a PDB, but not at the one the
    // thread stands at. Entered in the session's list by its own types, so that a hit surfaces as any breakpoint's.
    public static int Guard(DebugSession session, List<FrameInfo> frames)
    {
        int set = 0;
        foreach (FrameInfo frame in new[] { frames[0] }.Concat(frames.Skip(1).Where(f => Statements(f).Length > 0).Take(1)).DistinctBy(f => f.Token))
        {
            nint module = RuntimeNavigation.FindModule((nint)Field(session, "_pProcess"), Path.GetFileName(frame.ModulePath));
            foreach (SequencePoint point in Statements(frame))
            {
                if (frame.Token == frames[0].Token && point.Offset == frames[0].IlOffset) continue;
                if (!Breakpoints.TryCreateAtOffset(module, (uint)frame.Token, (uint)point.Offset, out nint function, out nint breakpoint)) { Console.WriteLine($"  no guard at line {point.StartLine} IL {point.Offset}"); continue; }
                Type placeType = typeof(DebugSession).GetNestedType("Place", Any)!, entryType = typeof(DebugSession).GetNestedType("BreakpointEntry", Any)!;
                System.Runtime.InteropServices.Marshal.AddRef(module);
                Array places = Array.CreateInstance(placeType, 1);
                places.SetValue(Activator.CreateInstance(placeType, module, function, breakpoint), 0);
                object entry = entryType.GetConstructors(Any).Single(c => c.GetParameters().Length == 3).Invoke([new LineBreakpointInfo(100_000 + set, "", "", point.StartLine, point.StartLine), places, null]);
                ((System.Collections.IList)Field(session, "_breakpoints")).Add(entry);
                set++;
            }
            RuntimeNavigation.Release(module);
        }
        return set;
    }

    private static SequencePoint[] Statements(FrameInfo frame)
    {
        if (string.IsNullOrEmpty(frame.ModulePath) || ((uint)frame.Token >> 24) != 0x06) return [];
        string pdb = Path.ChangeExtension(frame.ModulePath, ".pdb");
        if (!Symbols.TryGetValue(pdb, out MetadataReader? reader))
        {
            if (!File.Exists(pdb)) return [];
            Symbols[pdb] = reader = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(File.ReadAllBytes(pdb))).GetMetadataReader();
        }
        MethodDebugInformation info = reader.GetMethodDebugInformation(MetadataTokens.MethodDefinitionHandle((int)frame.Token & 0xFFFFFF).ToDebugInformationHandle());
        return info.SequencePointsBlob.IsNil ? [] : info.GetSequencePoints().Where(p => !p.IsHidden).ToArray();
    }
}

internal sealed class Silent : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly a) => Console.WriteLine($"  anomaly {a.Kind} at {a.Operation}: {a.Observed}");
}

internal static class Target
{
    private static volatile bool s_done;
    private static int s_kept;

    public static void Run()
    {
        var other = new Thread(() => { while (!s_done) { Shared(1); Thread.Sleep(1); } }) { IsBackground = true };
        other.Start();
        int sum = Cases(3);
        s_done = true;
        s_kept = sum; // LAST
    }

    public static void Rounds()
    {
        long sum = 0;
        for (int round = 0; round < 1000; round++)
        {
            sum += round; // BEFORE
            sum ^= 3; // AT
            sum -= 1;
        }
        Console.WriteLine(sum);
    }

    private static int Cases(int n)
    {
        int sum = 0; // CASES
        if (n > 2) sum += 1;
        else sum += 2;
        for (int i = 0; i < 2; i++) sum += i;
        for (int i = 0; i < 2; i++)
        {
            if (i == 1) continue;
            sum += i;
        }
        int left = 2;
        while (left-- > 0) sum++;
        switch (n)
        {
            case 1: sum += 10; break;
            case 3: sum += 30; break;
            default: sum += 50; break;
        }
        sum += n > 1 ? One(n) : 0;
        sum += Factorial(3);
        sum += Shared(n);
        foreach (int x in Two(n)) sum += x;
        try
        {
            sum += Throws(n);
        }
        catch (InvalidOperationException e) when (e.Message.Length > 0)
        {
            sum += 7;
        }
        finally
        {
            sum++;
        }
        sum += Many(n);
        return sum;
    }

    private static int One(int n)
    {
        int twice = n * 2; // ONE
        return twice;
    }

    private static int Factorial(int n)
    {
        if (n <= 1) return 1; // FACTORIAL
        int rest = Factorial(n - 1);
        return n * rest;
    }

    private static int Shared(int n)
    {
        int a = n; // SHARED
        a += 2;
        a += 3;
        return a;
    }

    private static IEnumerable<int> Two(int n)
    {
        yield return n; // ITERATOR
        yield return n + 1;
    }

    private static int Throws(int n)
    {
        if (n > 0) throw new InvalidOperationException("thrown on purpose"); // THROWS
        return n;
    }

    // 300 statements.
    private static int Many(int a)
    {
        if (a > 0) a--; // MANY
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++; a++;
        return a;
    }
}
