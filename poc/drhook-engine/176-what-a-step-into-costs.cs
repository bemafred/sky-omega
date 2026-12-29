#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 176 — what does a step into made of breakpoints cost in a program of 5,000 methods, and what does it do to the other threads?
// (ADR-024, the fourth of what is to be shown before it is built.)
//
// Why: a step into made of breakpoints has one at the first statement of every method with source (ADR-024). Setting and removing them takes time
// at every step, and every method another thread enters while the step is under way is a hit: a stop of the whole program, which DrHook runs on from.
//
// What: the probe writes a program of 50 classes with 100 methods each, builds it, and steps its main thread through three statements:
//   1  int a = n;            nothing is called
//   2  Array.Sort(data);     the library works, for some tens of milliseconds
//   3  a += C0.F0(a);        a method of the program's is called: the step ends in it
// with no other thread, with 4 that call a method and sleep 1 ms in turn (calm), and with 4 that call the 5,000 methods as fast as they can (fast).
// Three kinds of step:
//   steps   .NET's step into alone, asked for: on Windows arm64 the session's own step is the one made of breakpoints
//   made    breakpoints alone (probe 175), 5,000 and some; another thread's hit is run on from
//   shed    as made, and a breakpoint at a method's first statement that another thread hits is taken away for the rest of the step
//   built   the engine's own step into made of breakpoints (BreakpointStep, ADR-024 decision 4), which judges each hit where the callback
//           comes in; made and shed judge it in the probe, a round of stop and resume through the session for each
// A step that has not ended in 60 s is given up, and said so.
//
// No hypothesis that a number proves wrong: the numbers are what is asked for. Expected: setting 5,000 breakpoints costs about 0.1 ms each on
// omega-windows (ADR-021's measure), and the fast threads make a made step far slower.
//
// Run it twice: as it is, and with DOTNET_ROLL_FORWARD=Minor, which keeps the probe and its target on .NET 10.
//
// The assembly takes the name of the engine's integration tests to reach the engine's internals; DrHook is not changed.

using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Text.RegularExpressions;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;

string folder = Path.Combine(Path.GetTempPath(), "drhook-probe-176");
Directory.CreateDirectory(folder);
string source = Path.Combine(folder, "many.cs");
var text = new StringBuilder("""
    using System.Reflection;

    (int threads, bool fast) = (int.Parse(args[0]), args[1] == "fast");
    Func<int, int>[] all = [.. typeof(Stepped).Assembly.GetTypes().Where(t => t.Name.StartsWith('C')).SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)).Select(m => m.CreateDelegate<Func<int, int>>())];
    bool done = false;
    using var started = new CountdownEvent(threads);
    Thread[] others = [.. Enumerable.Range(0, threads).Select(seed => new Thread(() =>
    {
        long sum = 0;
        for (int i = seed * 1000; !Volatile.Read(ref done); i++)
        {
            sum += all[i % all.Length](1);
            if (i == seed * 1000) started.Signal();
            if (!fast) Thread.Sleep(1);
        }
    }))];
    foreach (Thread other in others) other.Start();
    started.Wait();
    int[] data = new int[400_000];
    new Random(7).NextBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan()));
    int result = Stepped.Through(all.Length, data);
    Volatile.Write(ref done, true);
    foreach (Thread other in others) other.Join();
    Console.WriteLine(result);

    static class Stepped
    {
        public static int Through(int n, int[] data)
        {
            int a = n; // STEPPED
            Array.Sort(data);
            a += C0.F0(a);
            return a;
        }
    }

    """);
for (int c = 0; c < 50; c++)
{
    text.AppendLine($"static class C{c}\n{{");
    for (int m = 0; m < 100; m++) text.AppendLine($"    public static int F{m}(int x) => x + {m};");
    text.AppendLine("}");
}
File.WriteAllText(source, text.ToString());
using (Process build = Process.Start(new ProcessStartInfo("dotnet", ["build", source, "-c", "Debug", "-v:m", "-p:TargetFramework=net10.0"]) { RedirectStandardOutput = true, UseShellExecute = false })!)
{
    string output = build.StandardOutput.ReadToEnd();
    build.WaitForExit();
    Match built = Regex.Match(output, @"-> (.+\.dll)\s*$", RegexOptions.Multiline);
    if (!built.Success) { Console.WriteLine($"the target did not build:\n{output}"); return 2; }
    string target = built.Groups[1].Value;
    int first = Array.FindIndex(File.ReadAllLines(source), l => l.TrimEnd().EndsWith("// STEPPED", StringComparison.Ordinal)) + 1;
    // With a number as argument: the fast threads alone, with that many breakpoints at most. What does one hit cost, by their number?
    if (args is [var limit])
    {
        Engine.Entries = int.Parse(limit);
        Console.WriteLine($"4 fast threads, made, {limit} breakpoints at most: {Steps("made", target, source, first, 4, "fast")}");
        return 0;
    }
    foreach ((int threads, string pace) in new[] { (0, "calm"), (4, "calm"), (4, "fast") })
        foreach (string kind in new[] { "steps", "made", "shed", "built" })
            Console.WriteLine($"{(threads == 0 ? "no other thread" : $"{threads} {pace} threads")}, {kind}: {Steps(kind, target, source, first, threads, pace)}");
}
Console.WriteLine($"RESULT on {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}");
return 0;

// The three steps, each with how long it took and what it met.
static string Steps(string kind, string target, string source, int first, int threads, string pace)
{
    string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    DebugSession session;
    try { session = DebugSession.Launch(dotnet, [target, $"{threads}", pace], workingDirectory: null, sink: new Silent(), entryModule: Path.GetFileNameWithoutExtension(target)); }
    catch (DebugEngineException e) { return $"NO LAUNCH, {e.Message}"; }
    var told = new List<string>();
    Counted counted = null!;
    if (kind == "built") session.StepByBreakpoints(step => counted = new Counted(step));
    if (kind == "steps") session.GuardSteps(_ => new NoStepBreakpoints());
    try
    {
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) return "no start";
        session.SetBreakpointAtLine(source, first);
        session.Resume();
        if (session.WaitForStop(TimeSpan.FromSeconds(60))?.Reason != StopReason.Breakpoint) return "no first stop";
        session.ClearBreakpoints();
        int thread = session.StoppedThreadId!.Value;
        for (int step = 1; step <= 3; step++)
        {
            List<FrameInfo> frames = Frames.WalkManagedFrames(Engine.StopThread(session));
            var clock = Stopwatch.StartNew();
            StopInfo? stop;
            string cost = "";
            if (kind is "steps" or "built")
            {
                session.StepInto();
                stop = session.WaitForStop(TimeSpan.FromSeconds(60));
                if (kind == "built") cost = $"; {counted.Made} steps made of breakpoints so far, {counted.RunOnFrom} stops run on from in this one";
            }
            else
            {
                Engine.Creating = TimeSpan.Zero;
                Dictionary<nint, Made> made = Engine.Make(session, frames, into: true, current: false);
                double set = clock.Elapsed.TotalMilliseconds;
                int foreign = 0, shed = 0;
                TimeSpan resuming = TimeSpan.Zero, waiting = TimeSpan.Zero;
                while (true)
                {
                    long before = Stopwatch.GetTimestamp();
                    session.Resume();
                    resuming += Stopwatch.GetElapsedTime(before);
                    before = Stopwatch.GetTimestamp();
                    stop = session.WaitForStop(TimeSpan.FromSeconds(60) - clock.Elapsed is { Ticks: > 0 } left ? left : TimeSpan.FromMilliseconds(1));
                    waiting += Stopwatch.GetElapsedTime(before);
                    if (stop is not { Reason: StopReason.Breakpoint } || session.StoppedThreadId == thread) break;
                    foreign++;
                    if (kind == "shed" && made.TryGetValue(Engine.HitPointer(session), out Made hit) && hit.Entry && hit.Caller == 0 && Breakpoints.Deactivate(Engine.HitPointer(session)) >= 0) shed++;
                }
                double ended = clock.Elapsed.TotalMilliseconds;
                if (stop is null) session.Pause();
                if (stop is null && session.WaitForStop(TimeSpan.FromSeconds(30)) is null) { told.Add($"step {step}: NOT ENDED in 60 s after {foreign} hits of other threads, and no pause in 30 s"); break; }
                session.ClearBreakpoints();
                cost = $"; {made.Count} breakpoints set in {set:F0} ms ({Engine.Creating.TotalMilliseconds:F0} ms of it in the runtime) and removed in {clock.Elapsed.TotalMilliseconds - ended:F0} ms; {foreign} hits of other threads ({resuming.TotalMilliseconds:F0} ms in Resume, {waiting.TotalMilliseconds:F0} ms waiting for a stop){(kind == "shed" ? $", {shed} breakpoints taken away" : "")}";
                if (stop is null) { told.Add($"step {step}: NOT ENDED in 60 s{cost}"); break; }
            }
            if (stop?.Reason is not (StopReason.Breakpoint or StopReason.Step)) { told.Add($"step {step}: {stop?.Reason.ToString() ?? "NOTHING in 60 s"}"); break; }
            FrameLocation top = session.GetStackFrameLocations()[0];
            told.Add($"step {step}: {clock.Elapsed.TotalMilliseconds:F0} ms to line {top.Line} of {Path.GetFileName(top.File ?? "?")}{cost}");
        }
    }
    catch (Exception e) { told.Add($"{e.GetType().Name}: {e.Message}"); }
    finally { session.Abandon(); session.Dispose(); }
    return "\n    " + string.Join("\n    ", told);
}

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

    /// <summary>How many places a step has at most: all, unless the probe asks how a hit's cost depends on their number.</summary>
    public static int Entries = int.MaxValue;

    /// <summary>The time spent in the runtime's own calls that set a breakpoint, since it was last put to zero.</summary>
    public static TimeSpan Creating;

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
                    if ((token == frames[0].Token && point.Offset == at && !current) || places.Count >= Entries) continue;
                    places[(token, point.Offset)] = true;
                }
            }
        }
        foreach (((int token, int offset), bool entry) in places)
        {
            long began = Stopwatch.GetTimestamp();
            int hr = Breakpoints.Create(module, (uint)token, (uint)offset, out nint function, out nint breakpoint);
            Creating += Stopwatch.GetElapsedTime(began);
            if (hr < 0) { Console.WriteLine($"  no breakpoint at {token:X8} IL {offset}"); continue; }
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

/// <summary>Counts the steps the engine made of breakpoints, and the stops of one step that were not for the caller.</summary>
internal sealed class Counted(IStepBreakpoints step) : IStepBreakpoints
{
    public int Made { get; private set; }
    public int RunOnFrom { get; private set; }

    public bool Make(nint thread, ResumeKind kind)
    {
        RunOnFrom = 0;
        bool made = step.Make(thread, kind);
        if (made) Made++;
        return made;
    }

    public void Set(ArmedStep armed) => step.Set(armed);
    public void SetAgain() => step.SetAgain();
    public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
    {
        StopInfo? judged = step.Judge(e, stop);
        if (judged is null) RunOnFrom++;
        return judged;
    }
    public StopInfo? AfterDecline(nint thread) => step.AfterDecline(thread);
    public void TakeAway() => step.TakeAway();
    public void GiveUp() => step.GiveUp();
    public void Forget() => step.Forget();
    public void Loaded(nint module) => step.Loaded(module);
}

internal sealed class Silent : IDebugEventSink
{
    public void OnEvent(string name) { }
    public void OnAnomaly(EngineAnomaly a) => Console.WriteLine($"  anomaly {a.Kind} at {a.Operation}: {a.Observed}");
}
