#!/usr/bin/env -S dotnet
#:project ../../src/DrHook.Engine/DrHook.Engine.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
#:property AssemblyName=DrHook.Engine.IntegrationTests

// Probe 185: when a step made of breakpoints ends in the wrong place beside threads that throw, had the stepped thread stood still?
//
// Why: in proving run 53245722107 a step over ended as a stop at the user's breakpoint, the one the walk had begun at, and not at the next
// statement (macOS arm64, .NET 11, 1 of 600 passes of WhileOtherThreadsMakeStopsThatAreToldToNobody). Two causes would look so:
//   a hit lost      the stepped thread passed the step's breakpoint and no hit was told: .NET's fault or DrHook's, and not known before
//   not held        .NET had passed the thread over when it stopped the program (finding 179): it ran on while the program was said to stand
//                   still, came round to the user's breakpoint and sent one more hit, which was told when the step began
//
// What: the target is this program itself. Its main thread walks a method of 12 statements for ever, and every second statement counts in a
// file both programs have mapped. So the count says where the thread is without asking .NET. Four other threads throw and catch all the time,
// as in the test. At every stop that is told, the probe reads the count, then where .NET says the thread stands, and the count once more
// before the program runs on. A count that moved meanwhile is a thread that ran during a stop. A count that is not the one of the line .NET
// names is a thread that ran on before the probe looked.
//
// Hypothesis: every step that ends in the wrong place belongs to a walk in which the thread was not held. Falsified by a wrong end in a walk
// whose every stop found the thread at rest where .NET said it stood: then a hit was lost.
//
// A stop whose thread is not where its hit was is told by the session in the stop's detail (finding 179). The probe counts those apart, and
// says how many threads that were not held the session did not name.
//
// The statements between the counts take the thread out of managed code and back, which is where .NET passes a thread over (finding 179):
//   yields     one to forty calls of Thread.Yield
//   compiles   a method made there and then, compiled and called: the three failures of that run that stood at one step of another test
//              (AStepIntoBesideThreadsThatCallMethods) were at a method's first call
//
// Two ways to walk: steps, as above, and breakpoints, which leaves every step out: the method's statements have breakpoints, set once before
// the program's code runs, and the probe only lets it run on from each to the next. And set-anew: the same, but at every stop all breakpoints
// but the one the thread stands at are removed and set again, which is what a step does.
//
// Found 2027-01-02, way compiles, 4 throwing threads: the hypothesis is falsified (finding 181). On omega (macOS arm64) a place the thread came to
// was passed with nothing told, the thread at rest at every stop: 9 in 139,030 steps made of breakpoints, 2 in 38,632 passes with breakpoints
// set anew, 1 in 134,768 of .NET's own steps, none in 119,834 passes with breakpoints set once. On omega-windows and omega-ubuntu: none.
//
// Arguments: [way, compiles] [seconds, 45] [steps, breakpoints, set-anew, or own for the step .NET makes itself; steps] [throwing threads, 4]. The probe and its target run on the newest .NET installed; DOTNET_ROLL_FORWARD=Minor keeps both on .NET 10.
//
// The assembly takes the name of the engine's integration tests to reach the step made of breakpoints on every platform.

using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Interop;

if (args is ["target", var mapped, var crossing, var throwing]) { Target.Run(mapped, crossing, int.Parse(throwing)); return 0; }

string way = args.Length > 0 ? args[0] : "compiles";
int seconds = args.Length > 1 ? int.Parse(args[1]) : 45;
bool own = args.Length > 2 && args[2] == "own", byStep = own || args.Length < 3 || args[2] == "steps", setAnew = args.Length > 2 && args[2] == "set-anew";
int throwers = args.Length > 3 ? int.Parse(args[3]) : 4;
string source = SourcePath();
string[] text = File.ReadAllLines(source);
int first = Array.FindIndex(text, l => l.EndsWith("// FIRST", StringComparison.Ordinal)) + 1, last = Array.FindIndex(text, l => l.EndsWith("// LAST", StringComparison.Ordinal)) + 1;
string dotnet = Path.Combine(Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
string file = Path.Combine(Path.GetTempPath(), $"drhook-185-{Environment.ProcessId}.count");
File.WriteAllBytes(file, new byte[8]);
using var map = MemoryMappedFile.CreateFromFile(new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete), null, 8, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
using MemoryMappedViewAccessor count = map.CreateViewAccessor(0, 8);

int walks = 0, steps = 0, named = 0, ranDuringAStop = 0, notWhereSaid = 0, wrongEnds = 0, wrongWithTheThreadAtRest = 0, refused = 0;
var said = new List<string>();
var calls = new Calls(() => count.ReadInt64(0));
DebugSession session = DebugSession.Launch(dotnet, [Path.Combine(AppContext.BaseDirectory, "DrHook.Engine.IntegrationTests.dll"), "target", file, way, $"{throwers}"],
    workingDirectory: null, sink: calls, entryModule: "DrHook.Engine.IntegrationTests");
Heard? heard = null;
var clock = Stopwatch.StartNew();
try
{
    if (!own) session.StepByBreakpoints(step => heard = new Heard(step, () => count.ReadInt64(0)));
    if (session.WaitForStop(TimeSpan.FromSeconds(30))?.Reason != StopReason.EntryModuleLoaded) { Console.WriteLine("RESULT(2) no start"); return 2; }
    var placed = new Dictionary<int, int>();
    for (int line = first; line < (byStep ? first + 1 : last); line++) placed[line] = session.SetBreakpointAtLine(source, line);
    bool over = false;
    while (!over && clock.Elapsed < TimeSpan.FromSeconds(seconds))
    {
        session.Resume();
        walks++;
        var walk = new List<string>();
        bool notHeld = false, wrong = false;
        for (int line = first; line < last && !wrong; line++)
        {
            if (line > first)
            {
                calls.Begin();
                // As a step does: every breakpoint but the one the thread stands at goes, and is set again before the program runs.
                if (setAnew)
                {
                    foreach (int other in placed.Keys.Where(l => l != line - 1).ToList()) session.RemoveBreakpoint(placed[other]);
                    foreach (int other in placed.Keys.Where(l => l != line - 1).ToList()) if ((placed[other] = session.SetBreakpointAtLine(source, other)) == 0) { refused++; said.Add($"walk {walks}: no breakpoint at line {other}"); }
                }
                if (byStep) session.StepOver(); else session.Resume();
                steps++;
            }
            StopInfo? stop = session.WaitForStop(TimeSpan.FromSeconds(15));
            long told = count.ReadInt64(0);
            if (stop is null or { EndsSession: true }) { walk.Add($"to line {line}: {stop?.Reason.ToString() ?? "no stop in 15 s"} {stop?.Detail}, count {told}, {count.ReadInt64(0)}"); wrong = over = true; break; }
            string frame = session.GetStackFrames().FirstOrDefault() ?? "no frame";
            int? at = session.GetStackFrameLocations().FirstOrDefault()?.Line;
            int? thread = session.StoppedThreadId;
            // time: as long as a caller may look at a stop; a thread that is held counts nothing in any time
            Thread.Sleep(2);
            long before = count.ReadInt64(0);

            // The walk's statements count at every second line, the first at FIRST: so many have counted when the thread stands at a line.
            bool moved = before != told, elsewhere = at is int l && l >= first && l < last && told % 6 != (l - first + 1) / 2 % 6;
            if (stop.Detail is not null) named++;
            if (moved) ranDuringAStop++;
            if (elsewhere) notWhereSaid++;
            notHeld |= moved || elsewhere || stop.Detail is not null;
            wrong = stop.Reason != (line == first || !byStep ? StopReason.Breakpoint : StopReason.Step) || at != line;
            walk.Add($"to line {line}: {stop.Reason} at {at?.ToString() ?? "no line"} ({frame}), thread {thread}, count {told}{(moved ? $" and then {before}" : "")}{(elsewhere ? ", which is not that line's" : "")}{(stop.Detail is null ? "" : ", named")}");
        }
        if (!wrong) { if (notHeld && said.Count < 6) said.Add($"walk {walks}, every step right, thread not held:\n      {string.Join("\n      ", walk.Where(w => w.Contains("then") || w.Contains("not that") || w.Contains("named")))}"); continue; }
        wrongEnds++;
        if (!notHeld) wrongWithTheThreadAtRest++;
        if (said.Count < 12) said.Add($"walk {walks}, WRONG END, thread {(notHeld ? "not held" : "at rest at every stop")}:\n      {string.Join("\n      ", walk.TakeLast(5))}\n      what the step that went wrong was told, in order:\n        {string.Join("\n        ", (heard?.SinceMade ?? calls.SinceBegun).TakeLast(16))}");
        // On to the walk's last breakpoint, so that the next walk begins at its first.
        while (!byStep && !over && session.GetStackFrameLocations().FirstOrDefault()?.Line != last - 1)
        {
            session.Resume();
            over = session.WaitForStop(TimeSpan.FromSeconds(15)) is null or { EndsSession: true };
        }
    }
}
finally { session.Abandon(); session.Dispose(); }
foreach (string one in said) Console.WriteLine($"    {one}");
count.Dispose();
map.Dispose();
try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"    left behind, the target has it open still: {file}"); }
Console.WriteLine($"RESULT({(wrongWithTheThreadAtRest == 0 ? 0 : 1)}) {way}, {(own ? "the runtime's own steps" : byStep ? "steps" : setAnew ? "breakpoints set anew" : "breakpoints")}, {throwers} throwers: {walks} walks, {steps} steps; stops with the thread not held: {ranDuringAStop} ran during the stop, {notWhereSaid} not where .NET said, {named} named by the session; "
    + $"wrong ends {wrongEnds}, of them with the thread at rest {wrongWithTheThreadAtRest}; refused {refused + (heard?.Refused ?? 0)}; {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}");
return wrongWithTheThreadAtRest == 0 ? 0 : 1;

static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

// The engine's step, and what it is told, in order, since it was last made. Every call comes with the target stopped.
internal sealed class Heard(IStepBreakpoints step, Func<long> count) : IStepBreakpoints
{
    private readonly List<string> _since = [];
    private int _thread;
    private const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    public int Refused { get; private set; }

    public string[] SinceMade { get { lock (_since) return [.. _since]; } }

    private void Say(string what) { lock (_since) _since.Add(what); }

    public bool Make(nint thread, ResumeKind kind)
    {
        if (kind is ResumeKind.StepOver or ResumeKind.Continue) { lock (_since) _since.Clear(); if (thread != 0) _thread = RuntimeNavigation.ThreadId(thread); }
        bool made = step.Make(thread, kind);
        // A place the runtime refused a breakpoint at is not told by the step (UnlistedBreakpoints.Set): named and placed, and not set.
        object own = typeof(BreakpointStep).GetField("_made", Private)!.GetValue(step)!;
        int placed = ((System.Collections.ICollection)typeof(UnlistedBreakpoints).GetField("_places", Private)!.GetValue(own)!).Count, set = ((System.Collections.ICollection)typeof(UnlistedBreakpoints).GetField("_set", Private)!.GetValue(own)!).Count;
        if (made && set != placed) Refused += placed - set;
        Say($"{kind}, made {made}, {set} breakpoints set at {placed} places, count {count()}");
        return made;
    }

    public StopInfo? Judge(in CallbackEvent e, StopInfo stop)
    {
        int thread = e.Thread == 0 ? 0 : RuntimeNavigation.ThreadId(e.Thread);
        string what = $"{e.Kind} {(e.Kind == CallbackKind.Exception ? e.Detail : "")} on {(thread == _thread ? "THE STEPPED THREAD" : "another thread")}, count {count()}";
        if (thread == _thread && e.Thread != 0)
            what += $"{(e.Breakpoint == 0 ? "" : $", at offset {Breakpoints.PlaceOf(e.Breakpoint, named: true)}")}, depth {Frames.Depth(e.Thread)}, in {string.Join(" < ", Frames.WalkManagedFrames(e.Thread).Take(4).Select(f => $"{f.Method}+{f.IlOffset}"))}";
        StopInfo? judged = step.Judge(e, stop);
        Say($"{what}: {(judged is null ? "run on from" : judged.Reason)}");
        return judged;
    }

    public void SetAgain(IReadOnlyCollection<int> standing) { Say("set again"); step.SetAgain(standing); }
    public StopInfo? AfterDecline(nint thread) => step.AfterDecline(thread);
    public void TakeAway() { Say("taken away"); step.TakeAway(); }
    public void GiveUp() { Say("given up"); step.GiveUp(); }
    public void Forget() => step.Forget();
    public void Loaded(nint module) => step.Loaded(module);
}

// What .NET called back with since the step began, for the steps .NET makes itself. The end of a step that DrHook took for one given up is
// among them as StepComplete: DrHook lets the program run on from it.
internal sealed class Calls(Func<long> count) : IDebugEventSink
{
    private readonly object _gate = new();
    private readonly List<string> _since = [];

    public IReadOnlyList<string> SinceBegun { get { lock (_gate) return [.. _since]; } }

    public void Begin() { lock (_gate) _since.Clear(); }
    public void OnEvent(string name) { lock (_gate) _since.Add($"{name}, count {count()}"); }
    public void OnAnomaly(EngineAnomaly anomaly) { lock (_gate) _since.Add($"anomaly {anomaly.Kind}: {anomaly.Observed}"); }
}

internal static unsafe class Target
{
    private static long* s_count;
    private static bool s_compiles;

    public static void Run(string file, string way, int throwers)
    {
        s_compiles = way == "compiles";
        using var map = MemoryMappedFile.CreateFromFile(new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete), null, 8, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
        using MemoryMappedViewAccessor view = map.CreateViewAccessor(0, 8);
        byte* at = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref at);
        s_count = (long*)at;
        for (int t = 0; t < throwers; t++) new Thread(() => { while (true) Caught(); }) { IsBackground = true, Name = "thrower" }.Start();
        while (true) Walk();
    }

    private static void Caught()
    {
        try { throw new InvalidOperationException("thrown on purpose"); }
        catch (InvalidOperationException) { }
    }

    private static void Crosses()
    {
        if (!s_compiles) { for (int i = Random.Shared.Next(1, 41); i > 0; i--) Thread.Yield(); return; }
        var made = new DynamicMethod("made", typeof(int), [typeof(int)]);
        ILGenerator il = made.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, Random.Shared.Next());
        il.Emit(OpCodes.Xor);
        il.Emit(OpCodes.Ret);
        made.CreateDelegate<Func<int, int>>()(1);
    }

    private static void Walk()
    {
        ++*s_count;   // FIRST
        Crosses();
        ++*s_count;
        Crosses();
        ++*s_count;
        Crosses();
        ++*s_count;
        Crosses();
        ++*s_count;
        Crosses();
        ++*s_count;
        Crosses();   // LAST
    }
}
