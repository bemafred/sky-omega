#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 175 — does a step made of breakpoints end where a plain step ends? (ADR-024, the second of what is to be shown before it is built.)
//
// Why: on Windows arm64 a step is to be made of DrHook's breakpoints, with none of .NET's step (ADR-024, finding 177). Probe 155 walked a program
// with breakpoints at statements alone, and a step that left its method ended one statement late. Probe 174 showed that the runtime takes a
// breakpoint at the place a method returns to.
//
// What: the target is this program itself, probe 155's with two methods more, walked from a statement to its last, one session per kind:
//   steps    .NET's steps, as DrHook steps today: where each one ends is the right answer
//   made     no step at all. Breakpoints at every statement of the method but the one the thread stands at, and at the address the nearest caller
//            with source stands at; a step into has one more at the first statement of every method with source, and at every statement of
//            an iterator's or an async method's body, which is entered again where it left off. Then the target runs
//   current  as made, with a breakpoint at the statement the thread stands at too
//   built    the engine's own step made of breakpoints (BreakpointStep), chosen for the session as on Windows arm64: a step over is made so, and a
//            step into is .NET's with guards beside it until ADR-024's decision 4 is built
// When the runtime tells that it has found the handler of an exception on the stepped thread, breakpoints are added at every statement of every
// caller with source of the method the step began in: the handler may be in one of them, and their finally blocks run on the way (the third of
// what is to be shown). The same when a step begins with an exception on the thread, in a finally that runs while it passes.
// A hit of another thread is run on from. So is a hit in a frame deeper than the step began in, unless it is a step into at a method's first
// statement, and a hit at the caller's address in any frame but the caller's.
//
// Hypothesis: a made step ends where a plain one does, at every stop of every walk. The two new walks are there to prove it wrong: a lambda of one
// line that a library calls in a loop (ONELINE), where the next stop is the statement the thread stands at, in a new call; and statements that loop
// back to themselves (SPINS), where a breakpoint at that statement would end the step after one turn. Each difference is printed.
//
// Run it twice: as it is, and with DOTNET_ROLL_FORWARD=Minor, which keeps the probe and its target on .NET 10.
//
// The assembly takes the name of the engine's integration tests to reach the engine's internals; DrHook is not changed.

using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;

if (args is ["target"]) { Target.Run(); return 0; }

int[] differences = [0, 0, 0];
// A walk of steps over from the first statement of each method, and one of steps into from the first of them all.
foreach ((string first, bool into) in new[] { ("CASES", false), ("ONE", false), ("FACTORIAL", false), ("SHARED", false), ("ITERATOR", false), ("THROWS", false), ("SAME", false), ("THROUGH", false), ("MANY", false), ("LAMBDAS", false), ("ONELINE", false), ("BLOCK", false), ("SPINS", false), ("CASES", true) })
{
    Task<List<string>>[] walks = [.. new[] { "steps", "made", "current", "built" }.Select(kind => Task.Run(() => Walk(kind, first, into)))];
    if (first is "ONELINE" or "BLOCK") foreach ((string kind, Task<List<string>> walk) in new[] { "steps", "made", "current" }.Zip(walks)) Console.WriteLine($"  {first}, {kind}:\n    {string.Join("\n    ", walk.Result.Take(9))}");
    // The places a walk of .NET's steps stops at and the made one never does, and the other way round.
    foreach ((string name, int one, int other) in new[] { (".NET's steps alone", 0, 1), ("made steps alone", 1, 0) })
        if (walks[one].Result.Except(walks[other].Result).ToList() is { Count: > 0 } alone) Console.WriteLine($"  {first} {(into ? "into" : "over")}, places of {name}:\n    {string.Join("\n    ", alone)}");
    differences[0] += Compare($"{first} {(into ? "into" : "over")}, made", walks[0].Result, walks[1].Result);
    differences[1] += Compare($"{first} {(into ? "into" : "over")}, current", walks[0].Result, walks[2].Result);
    differences[2] += Compare($"{first} {(into ? "into" : "over")}, built", walks[0].Result, walks[3].Result);
}
Console.WriteLine($"RESULT {differences[0]} differences made, {differences[1]} with the current statement too, {differences[2]} as built, on {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}");
return 0;

// Where a stop from each place ends, against where the plain step from the same place, on the same visit to it, ended.
static int Compare(string name, List<string> right, List<string> seen)
{
    Dictionary<(string, int), string> ends = Ends(right);
    int same = 0, other = 0;
    foreach (var ((place, visit), end) in Ends(seen))
    {
        if (!ends.TryGetValue((place, visit), out string? expected)) continue;
        if (expected == end) { same++; continue; }
        other++;
        Console.WriteLine($"  {name}: from {place}, visit {visit}: a plain step ends at {expected}, this one at {end}");
    }
    Console.WriteLine($"{name}: {same} as a plain step, {other} not; the walk {(seen[^1] == right[^1] ? "reached the end" : $"ended at {seen[^1]}")}, {seen.Count} stops to {right.Count}");
    return other + (seen[^1] == right[^1] ? 0 : 1);
}

static Dictionary<(string, int), string> Ends(List<string> stops)
{
    var visits = new Dictionary<string, int>();
    var ends = new Dictionary<(string, int), string>();
    for (int i = 0; i + 1 < stops.Count; i++)
        ends[(stops[i], visits[stops[i]] = visits.GetValueOrDefault(stops[i]) + 1)] = stops[i + 1];
    return ends;
}

static List<string> Walk(string kind, string first, bool into)
{
    string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    var stops = new List<string>();
    DebugSession session;
    try { session = DebugSession.Launch(dotnet, [Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll"), "target"], workingDirectory: null, sink: new Silent(), entryModule: "DrHook.Engine.IntegrationTests"); }
    catch (DebugEngineException e) { Console.WriteLine($"{first} {(into ? "into" : "over")}, {kind}: NO LAUNCH, {e.Message}"); return [$"no launch: {e.Message}"]; }
    int foreign = 0, deeper = 0, elsewhere = 0, handlers = 0, inFlight = 0;
    var measures = new SortedSet<string>();
    var setting = new List<(double Milliseconds, int Count)>();
    try
    {
        if (kind == "built") session.StepByBreakpoints(step => step);
        // Elsewhere the walk the others are measured by is .NET's step alone. On Windows arm64 it is .NET's step with the guards beside it, as it
        // was there until the step made of breakpoints became the session's own (2026-12-29): without this line it would be measured by itself.
        else if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64) session.GuardSteps(guard => guard);
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) throw new InvalidOperationException("no start");
        // Shared is run by another thread too, with 1: the walk is the main thread's.
        session.SetBreakpointAtLine(SourcePath(), LineOf("// " + first), first == "SHARED" ? session.Compile(new BreakpointPolicySpec(Condition: "n == 3")) : null);
        session.Resume();
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) throw new InvalidOperationException("no first stop");
        session.ClearBreakpoints();
        if (kind is "made" or "current") session.ArmExceptionFilter("*", ExceptionStopKind.CatchHandlerFound);
        int thread = session.StoppedThreadId!.Value;
        var clock = Stopwatch.StartNew();
        while (stops.Count < 1200)
        {
            List<FrameInfo> frames = Frames.WalkManagedFrames(Engine.StopThread(session));
            stops.Add(Engine.Describe(session, frames));
            if (stops[^1].Contains("LAST")) break;
            StopInfo? stop;
            if (kind is "steps" or "built")
            {
                if (into) session.StepInto(); else session.StepOver();
                stop = session.WaitForStop(TimeSpan.FromSeconds(10));
            }
            else
            {
                // How deep the thread is, by two measures: every frame (Frames.Depth), and the frames of methods (the walk's).
                int depth = Frames.Depth(Engine.StopThread(session));
                long began = Stopwatch.GetTimestamp();
                Dictionary<nint, Made> made = Engine.Make(session, frames, into, current: kind == "current");
                // An exception is on its way on this thread, or in its handler: the method may be left for a caller's finally or catch.
                if (ExceptionInspector.CurrentExceptionTypeName(Engine.StopThread(session)) is not null) { Engine.MakeOfCallers(session, made, frames, 1); inFlight++; }
                setting.Add((Stopwatch.GetElapsedTime(began).TotalMilliseconds, made.Count));
                while (true)
                {
                    session.Resume();
                    stop = session.WaitForStop(TimeSpan.FromSeconds(10));
                    // The runtime has found the handler of an exception, and nothing is unwound yet. If the handler is in a caller, the
                    // stepped method is left for it, and for the finally blocks on the way.
                    if (stop is { Reason: StopReason.Exception, ExceptionKind: ExceptionStopKind.CatchHandlerFound })
                    {
                        if (session.StoppedThreadId != thread) continue;
                        List<FrameInfo> thrown = Frames.WalkManagedFrames(Engine.StopThread(session));
                        Engine.MakeOfCallers(session, made, thrown, thrown.Count - frames.Count + 1);
                        handlers++;
                        continue;
                    }
                    if (stop is not { Reason: StopReason.Breakpoint }) break;
                    if (session.StoppedThreadId != thread) { foreign++; continue; }
                    if (!made.TryGetValue(Engine.HitPointer(session), out var hit)) break;
                    int now = Frames.Depth(Engine.StopThread(session)), methods = Frames.WalkManagedFrames(Engine.StopThread(session)).Count;
                    if ((now - depth) != (methods - frames.Count)) measures.Add($"{now - depth} frames deeper, {methods - frames.Count} methods deeper");
                    if (hit.Caller > 0) { if (methods > frames.Count - hit.Caller) { elsewhere++; continue; } break; }
                    if (methods > frames.Count && !(into && hit.Entry)) { deeper++; continue; }
                    break;
                }
                if (stop?.Reason == StopReason.Breakpoint) session.ClearBreakpoints();
            }
            if (stop?.Reason is not (StopReason.Breakpoint or StopReason.Step)) { stops.Add($"{stop?.Reason.ToString() ?? "NOTHING in 10 s"}"); break; }
        }
        string cost = setting.Count == 0 ? "" : $"; breakpoints set in {setting.Average(a => a.Milliseconds):F1} ms for {setting.Average(a => a.Count):F0}, at most {setting.MaxBy(a => a.Count).Milliseconds:F1} ms for {setting.Max(a => a.Count)}";
        Console.WriteLine($"{first} {(into ? "into" : "over")}, {kind}: {stops.Count} stops, {clock.Elapsed.TotalMilliseconds / stops.Count:F1} ms each{cost}; hits run on from: {foreign} of another thread, {deeper} deeper, {elsewhere} at the caller's address in another frame; {handlers} handlers found, {inFlight} steps begun with an exception on the thread{(measures.Count > 0 ? "; the two measures of depth differ: " + string.Join(", ", measures) : "")}");
    }
    catch (Exception e) { stops.Add($"{e.GetType().Name}: {e.Message}"); }
    finally { session.Abandon(); session.Dispose(); }
    return stops;
}

static int LineOf(string marker) => Array.FindIndex(File.ReadAllLines(SourcePath()), l => l.TrimEnd().EndsWith(marker, StringComparison.Ordinal)) + 1;
static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

/// <summary>A breakpoint a step is made of: at a statement, the first of its method or not (Entry); or at the address the frame at index Caller
/// stands at, where the stepped method returns to.</summary>
internal readonly record struct Made(int Token, int Offset, bool Entry, int Caller);

// What the probe takes from inside the engine.
internal static unsafe class Engine
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Dictionary<string, MetadataReader> Symbols = new();
    private static readonly Guid IID_ICorDebugNativeFrame = new("03E26314-4F76-11D3-88C6-006097945418");
    private static object Field(object of, string name) => of.GetType().GetField(name, Any)!.GetValue(of)!;
    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    public static nint StopThread(DebugSession session) => ((CallbackPump)Field(session, "_pump")).StopThread;

    public static nint HitPointer(DebugSession session) => ((CallbackPump)Field(session, "_pump")).LastBreakpointPointer;

    public static string Describe(DebugSession session, List<FrameInfo> frames)
    {
        FrameLocation top = session.GetStackFrameLocations()[0];
        string text = top is { File: { } file, Line: int line } ? File.ReadLines(file).ElementAt(line - 1).Trim() : top.Display;
        if (text.Length > 60) text = text[..60];
        SequencePoint[] points = frames.Count == 0 ? [] : Statements(frames[0]);
        string within = points.Any(p => p.Offset == frames[0].IlOffset) ? "" : " (inside it)";
        return $"[{frames.Count}] {top.Line} IL {(frames.Count == 0 ? -1 : frames[0].IlOffset)} {text}{within}";
    }

    // The breakpoints a step is made of, each with what it is. Entered in the session's list by its own types, so that a hit surfaces as any
    // breakpoint's, and ClearBreakpoints takes them away.
    public static Dictionary<nint, Made> Make(DebugSession session, List<FrameInfo> frames, bool into, bool current)
    {
        var made = new Dictionary<nint, Made>();
        nint process = (nint)Field(session, "_pProcess");
        nint module = RuntimeNavigation.FindModule(process, Path.GetFileName(frames[0].ModulePath));
        // The statement the thread stands at: the last one that begins at or before its offset.
        SequencePoint[] own = Statements(frames[0]);
        int at = own.Where(p => p.Offset <= frames[0].IlOffset).Select(p => p.Offset).DefaultIfEmpty(-1).Max();
        var places = new Dictionary<(int Token, int Offset), bool>();
        foreach (SequencePoint point in own)
            if (current || point.Offset != at) places[(frames[0].Token, point.Offset)] = false;
        if (into)
        {
            MetadataReader reader = Symbols[Path.ChangeExtension(frames[0].ModulePath, ".pdb")];
            foreach (MethodDebugInformationHandle handle in reader.MethodDebugInformation)
            {
                MethodDebugInformation info = reader.GetMethodDebugInformation(handle);
                if (info.SequencePointsBlob.IsNil) continue;
                int token = 0x06000000 | MetadataTokens.GetRowNumber(handle);
                // An iterator's or an async method's body (MoveNext) is entered again where it left off, so every statement of it is a way in.
                bool entered = !info.GetStateMachineKickoffMethod().IsNil;
                foreach (SequencePoint point in info.GetSequencePoints().Where(p => !p.IsHidden).Take(entered ? int.MaxValue : 1))
                {
                    if ((token == frames[0].Token && point.Offset == at && !current)) continue;
                    places[(token, point.Offset)] = true;
                }
            }
        }
        foreach (((int token, int offset), bool entry) in places)
        {
            if (Breakpoints.Create(module, (uint)token, (uint)offset, out nint function, out nint breakpoint) < 0) { Console.WriteLine($"  no breakpoint at {token:X8} IL {offset}"); continue; }
            System.Runtime.InteropServices.Marshal.AddRef(module);
            Enter(session, module, function, breakpoint, 100_000 + made.Count);
            made[breakpoint] = new Made(token, offset, entry, 0);
        }
        RuntimeNavigation.Release(module);
        int caller = frames.FindIndex(1, f => Statements(f).Length > 0);
        if (caller > 0 && PlaceAt(session, caller, 100_000 + made.Count) is var placed and not 0) made[placed] = new Made(0, 0, false, caller);
        return made;
    }

    // A breakpoint more at every statement of every method with source on the stack, from the frame at `from` down.
    public static void MakeOfCallers(DebugSession session, Dictionary<nint, Made> made, List<FrameInfo> frames, int from)
    {
        nint process = (nint)Field(session, "_pProcess");
        foreach (FrameInfo frame in frames.Skip(from).Where(f => Statements(f).Length > 0).DistinctBy(f => (f.ModulePath, f.Token)))
        {
            nint module = RuntimeNavigation.FindModule(process, Path.GetFileName(frame.ModulePath));
            foreach (int offset in Statements(frame).Select(p => p.Offset).Distinct())
            {
                if (made.Values.Any(m => m.Caller == 0 && (m.Token, m.Offset) == (frame.Token, offset)) || Breakpoints.Create(module, (uint)frame.Token, (uint)offset, out nint function, out nint breakpoint) < 0) continue;
                System.Runtime.InteropServices.Marshal.AddRef(module);
                Enter(session, module, function, breakpoint, 200_000 + made.Count);
                made[breakpoint] = new Made(frame.Token, offset, false, 0);
            }
            RuntimeNavigation.Release(module);
        }
    }

    // A breakpoint in the compiled code of the frame WalkManagedFrames gives at `index`, at the address the frame stands at (probe 174).
    private static nint PlaceAt(DebugSession session, int index, int id)
    {
        nint frame = Frames.FrameAt(StopThread(session), index);
        if (frame == 0) return 0;
        Guid iid = IID_ICorDebugNativeFrame;
        nint native, code = 0, breakpoint = 0, function = 0, module = 0;
        int hr = ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(frame, 0))(frame, &iid, &native);
        if (hr < 0) { RuntimeNavigation.Release(frame); Console.WriteLine($"  no native frame 0x{hr:X8}"); return 0; }
        uint offset = 0;
        hr = ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(native, 11))(native, &offset);                          // ICorDebugNativeFrame::GetIP
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(native, 4))(native, &code);                 // ICorDebugFrame::GetCode
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(code, 7))(code, offset, &breakpoint); // ICorDebugCode::CreateBreakpoint, which activates it
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(frame, 5))(frame, &function);               // ICorDebugFrame::GetFunction
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(function, 3))(function, &module);           // ICorDebugFunction::GetModule
        if (code != 0) RuntimeNavigation.Release(code);
        RuntimeNavigation.Release(native);
        RuntimeNavigation.Release(frame);
        if (hr < 0) { Console.WriteLine($"  no breakpoint at the caller's address 0x{hr:X8}"); return 0; }
        Enter(session, module, function, breakpoint, id);
        return breakpoint;
    }

    private static void Enter(DebugSession session, nint module, nint function, nint breakpoint, int id)
    {
        Type placeType = typeof(DebugSession).GetNestedType("Place", Any)!, entryType = typeof(DebugSession).GetNestedType("BreakpointEntry", Any)!;
        Array places = Array.CreateInstance(placeType, 1);
        places.SetValue(Activator.CreateInstance(placeType, module, function, breakpoint), 0);
        object entry = entryType.GetConstructors(Any).Single(c => c.GetParameters().Length == 3).Invoke([new LineBreakpointInfo(id, "", "", 0, 0), places, null]);
        ((System.Collections.IList)Field(session, "_breakpoints")).Add(entry);
    }

    private static SequencePoint[] Statements(FrameInfo frame)
    {
        if (string.IsNullOrEmpty(frame.ModulePath) || ((uint)frame.Token >> 24) != 0x06) return [];
        string pdb = Path.ChangeExtension(frame.ModulePath, ".pdb");
        lock (Symbols)
        {
            if (!Symbols.TryGetValue(pdb, out MetadataReader? reader))
            {
                if (!File.Exists(pdb)) return [];
                Symbols[pdb] = reader = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(File.ReadAllBytes(pdb))).GetMetadataReader();
            }
            MethodDebugInformation info = reader.GetMethodDebugInformation(MetadataTokens.MethodDefinitionHandle(frame.Token & 0xFFFFFF).ToDebugInformationHandle());
            return info.SequencePointsBlob.IsNil ? [] : info.GetSequencePoints().Where(p => !p.IsHidden).ToArray();
        }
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
        sum += Same(n);
        try
        {
            sum += Through(n);
        }
        catch (InvalidOperationException)
        {
            sum += 9;
        }
        sum += Many(n);
        sum += Lambdas(n);
        sum += Spins(n);
        return sum;
    }

    // A lambda of one line, which the library calls three times: after its statement comes the same statement, in a new call.
    private static int Lambdas(int n)
    {
        int sum = 0; // LAMBDAS
        Array.ForEach(new[] { n, n + 1, n + 2 },
            x => sum += x); // ONELINE
        Array.ForEach(new[] { n, n + 1 }, x =>
        {
            sum += x; // BLOCK
        });
        return sum;
    }

    // Statements that loop back to themselves.
    private static int Spins(int n)
    {
        int left = n; // SPINS
        while (left-- > 0) ;
        for (int i = 0; i < n; i++) { }
        do left++; while (left < n);
        return left;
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

    // The handler is in the method that throws.
    private static int Same(int n)
    {
        try
        {
            if (n > 0) throw new InvalidOperationException("thrown on purpose"); // SAME
            n++;
        }
        catch (InvalidOperationException)
        {
            n += 5;
        }
        return n;
    }

    // The handler is two methods up, and this method's finally runs on the way.
    private static int Through(int n)
    {
        try
        {
            return Throws(n); // THROUGH
        }
        finally
        {
            s_kept++;
        }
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
