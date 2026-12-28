#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 174 — does .NET take a breakpoint at the place a method returns to? (ADR-024, the first of what is to be shown before it is built.)
//
// Why: on Windows arm64 a step is to be made of DrHook's breakpoints, with none of .NET's step (ADR-024, finding 177). A step out, and a step over
// a method's last statement, end where the method returns to. That place is inside a statement of the caller, so it has no IL offset of a statement:
// it needs a breakpoint in the caller's compiled code, at the frame's own address (ICorDebugCode::CreateBreakpoint on the native code).
//
// What: the target is this program itself. For each case a session stops in a method, and then ends the method in one of three ways:
//   out      .NET's step out, as DrHook steps today: where it ends is the right answer
//   over     .NET's steps over, until the method is left
//   placed   a breakpoint at the address of the nearest caller that has source, and the target runs. A hit of another thread, or of a frame
//            deeper than that caller, is run on from, and counted
// Each then runs to the target's last statement, to show that nothing is left behind.
//
// Hypothesis: the runtime takes the breakpoint, and `placed` ends at the place `out` ends at, in every case but `library`. There `out` ends in
// the library's code, which has no source, and `placed` is to end where the steps over do, in the caller that has. Each difference is printed.
//
// Run it twice: as it is, and with DOTNET_ROLL_FORWARD=Minor, which keeps the probe and its target on .NET 10.
//
// The assembly takes the name of the engine's integration tests to reach the engine's internals; DrHook is not changed.

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;

if (args is ["target"]) { Target.Run(); return 0; }

int differences = 0;
// A case: the statement the session stops at, at which visit of it, and the kind whose end `placed` is to have.
foreach ((string name, string first, int visit, int as_) in new[] { ("plain", "INSIDE", 1, 0), ("recursion", "FACTORIAL", 2, 0), ("generic of int", "DEEP", 1, 0), ("generic of string", "DEEP", 2, 0), ("another thread", "BOTH", 1, 0), ("library", "LAMBDA", 1, 1) })
{
    Task<string>[] ends = [.. new[] { "out", "over", "placed" }.Select(kind => Task.Run(() => End(kind, first, visit)))];
    Console.WriteLine($"{name}:\n  out     {ends[0].Result}\n  over    {ends[1].Result}\n  placed  {ends[2].Result}");
    if (Place(ends[as_].Result) != Place(ends[2].Result) || ends[2].Result.Contains("NOT REACHED")) { differences++; Console.WriteLine($"  DIFFERENT: placed, from {(as_ == 0 ? "out" : "over")}"); }
    if (Place(ends[0].Result) != Place(ends[1].Result)) Console.WriteLine("  over ends elsewhere than out");
}
Console.WriteLine($"RESULT {differences} differences, on {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}");
return 0;

static string Place(string end) => end.Split(';')[0];

// Where the method the session stopped in ends, and what was met on the way: "place; notes".
static string End(string kind, string first, int visit)
{
    string dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root ? root : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    using DebugSession session = DebugSession.Launch(dotnet, [Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll"), "target"], workingDirectory: null, sink: new Silent(), entryModule: "DrHook.Engine.IntegrationTests");
    try
    {
        if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) return "no start";
        session.SetBreakpointAtLine(SourcePath(), LineOf("// " + first));
        for (int i = 0; i < visit; i++)
        {
            session.Resume();
            if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.Breakpoint) return $"no stop at {first}, visit {i + 1}";
        }
        session.ClearBreakpoints();
        int thread = session.StoppedThreadId!.Value;
        List<FrameInfo> frames = Frames.WalkManagedFrames(Engine.StopThread(session));
        int depth = Frames.Depth(Engine.StopThread(session));
        string end, notes = "";
        if (kind == "out")
        {
            session.StepOut();
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(10));
            end = stop?.Reason == StopReason.Step ? Engine.Describe(session) : $"{stop?.Reason.ToString() ?? "NOTHING in 10 s"}";
        }
        else if (kind == "over")
        {
            int steps = 0;
            end = "";
            while (steps < 12 && end.Length == 0)
            {
                session.StepOver();
                steps++;
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(10));
                if (stop?.Reason != StopReason.Step) end = $"{stop?.Reason.ToString() ?? "NOTHING in 10 s"}";
                else if (Frames.Depth(Engine.StopThread(session)) != depth || Frames.WalkManagedFrames(Engine.StopThread(session))[0].Token != frames[0].Token) end = Engine.Describe(session);
            }
            notes = $"; {steps} steps";
        }
        else
        {
            int caller = frames.FindIndex(1, f => Engine.Statements(f).Length > 0);
            if (caller < 0) return "no caller with source";
            (int hr, string told) = Engine.PlaceAt(session, caller);
            if (hr < 0) return $"REFUSED 0x{hr:X8}; {told}";
            int foreign = 0, deeper = 0;
            end = "";
            while (end.Length == 0)
            {
                session.Resume();
                StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(10));
                if (stop?.Reason != StopReason.Breakpoint) end = $"{stop?.Reason.ToString() ?? "NOTHING in 10 s"}";
                else if (session.StoppedThreadId != thread) foreign++;
                else if (Frames.Depth(Engine.StopThread(session)) > depth - caller) deeper++;
                else end = Engine.Describe(session);
            }
            notes = $"; {told}; hits run on from: {foreign} of another thread, {deeper} deeper";
            session.ClearBreakpoints();
        }
        if (end.StartsWith('[') && session.SetBreakpointAtLine(SourcePath(), LineOf("// LAST")) > 0)
        {
            session.Resume();
            StopInfo? last = session.WaitForStop(TimeSpan.FromSeconds(10));
            if (last?.Reason != StopReason.Breakpoint || !Engine.Describe(session).Contains("LAST")) notes += $"; THE END WAS NOT REACHED: {last?.Reason.ToString() ?? "nothing in 10 s"}";
        }
        return end + notes;
    }
    finally { session.Abandon(); session.Dispose(); }
}

static int LineOf(string marker) => Array.FindIndex(File.ReadAllLines(SourcePath()), l => l.TrimEnd().EndsWith(marker, StringComparison.Ordinal)) + 1;
static string SourcePath([CallerFilePath] string path = "") => path;

// What the probe takes from inside the engine.
internal static unsafe class Engine
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Dictionary<string, MetadataReader> Symbols = new();
    private static readonly Guid IID_ICorDebugNativeFrame = new("03E26314-4F76-11D3-88C6-006097945418");
    private static object Field(object of, string name) => of.GetType().GetField(name, Any)!.GetValue(of)!;
    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    public static nint StopThread(DebugSession session) => ((CallbackPump)Field(session, "_pump")).StopThread;

    // "[managed frames] line, IL offset, the line's text", and whether the offset is inside a statement.
    public static string Describe(DebugSession session)
    {
        List<FrameInfo> frames = Frames.WalkManagedFrames(StopThread(session));
        FrameLocation top = session.GetStackFrameLocations()[0];
        string text = top is { File: { } file, Line: int line } ? File.ReadLines(file).ElementAt(line - 1).Trim() : top.Display;
        if (text.Length > 70) text = text[..70];
        string within = frames.Count == 0 || Statements(frames[0]).Any(p => p.Offset == frames[0].IlOffset) ? "" : " (inside it)";
        return $"[{frames.Count}] line {top.Line?.ToString() ?? "-"} IL {(frames.Count == 0 ? -1 : frames[0].IlOffset)} {text}{within}";
    }

    // A breakpoint in the compiled code of the frame WalkManagedFrames gives at `index`, at the address the frame stands at: where its callee
    // returns to. Entered in the session's list by its own types, so that a hit surfaces as any breakpoint's.
    public static (int Hr, string Told) PlaceAt(DebugSession session, int index)
    {
        nint frame = Frames.FrameAt(StopThread(session), index);
        if (frame == 0) return (-1, "no frame");
        Guid iid = IID_ICorDebugNativeFrame;
        nint native, code = 0, breakpoint = 0, function = 0, module = 0;
        int hr = ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(frame, 0))(frame, &iid, &native);
        if (hr < 0) { RuntimeNavigation.Release(frame); return (hr, "the frame is no ICorDebugNativeFrame"); }
        uint offset = 0, size = 0;
        int isIl = -1;
        hr = ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(native, 11))(native, &offset);                          // ICorDebugNativeFrame::GetIP
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(native, 4))(native, &code);                 // ICorDebugFrame::GetCode
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, int*, int>)Slot(code, 3))(code, &isIl);                      // ICorDebugCode::IsIL
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(code, 6))(code, &size);                     // ICorDebugCode::GetSize
        string told = $"offset 0x{offset:X} in {size} bytes of {(isIl == 0 ? "compiled code" : isIl == 1 ? "IL" : "?")}";
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(code, 7))(code, offset, &breakpoint); // ICorDebugCode::CreateBreakpoint, which activates it
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(frame, 5))(frame, &function);               // ICorDebugFrame::GetFunction
        if (hr >= 0) hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(function, 3))(function, &module);           // ICorDebugFunction::GetModule
        if (code != 0) RuntimeNavigation.Release(code);
        RuntimeNavigation.Release(native);
        RuntimeNavigation.Release(frame);
        if (hr < 0) return (hr, told);
        Type placeType = typeof(DebugSession).GetNestedType("Place", Any)!, entryType = typeof(DebugSession).GetNestedType("BreakpointEntry", Any)!;
        Array places = Array.CreateInstance(placeType, 1);
        places.SetValue(Activator.CreateInstance(placeType, module, function, breakpoint), 0);
        object entry = entryType.GetConstructors(Any).Single(c => c.GetParameters().Length == 3).Invoke([new LineBreakpointInfo(100_000, "", "", 0, 0), places, null]);
        ((System.Collections.IList)Field(session, "_breakpoints")).Add(entry);
        return (hr, told);
    }

    public static SequencePoint[] Statements(FrameInfo frame)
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
    private static int s_returned;
    private static int s_kept;

    public static void Run()
    {
        var other = new Thread(() => { while (!s_done) { Twin(1); Thread.Sleep(1); } }) { IsBackground = true };
        other.Start();
        int sum = Caller(3);
        sum += Factorial(4);
        sum += Wide(6);
        sum += Wide("six");
        sum += Twin(2);
        sum += Library(7);
        s_done = true;
        s_kept = sum; // LAST
    }

    private static int Caller(int n)
    {
        int sum = 0;
        sum += Callee(n);
        sum += 1;
        return sum;
    }

    private static int Callee(int n)
    {
        int twice = n * 2; // INSIDE
        return twice;
    }

    // At its second visit the caller is Factorial too, and Factorial(2) comes back to the same address first, one frame deeper.
    private static int Factorial(int n)
    {
        if (n <= 1) return 1; // FACTORIAL
        int rest = Factorial(n - 1);
        return n * rest;
    }

    // The runtime compiles this once for int and once for every reference type: two bodies of compiled code.
    private static int Wide<T>(T value)
    {
        int sum = 0;
        sum += Deep(value is string text ? text.Length : 1);
        return sum;
    }

    private static int Deep(int n)
    {
        int more = n + 1; // DEEP
        return more;
    }

    private static int Twin(int n)
    {
        int sum = 0;
        sum += Both(n);
        Interlocked.Increment(ref s_returned);
        return sum;
    }

    // The main thread stays in here until the other thread has come back to Twin once more.
    private static int Both(int n)
    {
        if (n == 2)
        {
            int before = Volatile.Read(ref s_returned); // BOTH
            while (Volatile.Read(ref s_returned) == before) Thread.Sleep(1);
        }
        return n;
    }

    // The lambda's caller is the library's Array.ForEach, which has no source: the nearest caller with source is this method.
    private static int Library(int n)
    {
        int sum = 0;
        Array.ForEach(new[] { n, n + 1 }, x =>
        {
            sum += x; // LAMBDA
        });
        return sum;
    }
}
