// Where the thread of a breakpoint's hit stands when the hit is judged.
//
// The runtime tells a hit when a thread reaches a breakpoint, and holds the program with that thread there. So at the hit the thread's
// newest frame runs the breakpoint's method. DrHook took that for granted: a condition was read in the newest frame, and a step's end
// was the newest frame's line.
//
// Twice it did not hold, and neither time said why:
//   - 2026-12-29, Windows arm64, .NET 10.0.16, probe 173: a condition was read on a thread whose newest frame was none of the program's,
//     and the stop was told as the condition's fault. The thread's other frames were not recorded.
//   - 2026-12-30, Linux x64, .NET 11, Build and test 52768404010: a step into ended on its own thread five times at a place with no
//     line. The frames were not recorded.
// What was not known then: whether the thread had gone on from the breakpoint before the hit was told, or stood there under frames of the
// runtime's own. The two look different in the thread's frames, and this names which it is.
//
// Since 2026-12-31 it is known for a breakpoint's hit (probe 180, finding 179): the thread had gone on. The hit is real and is that thread's
// own, and it is told after the thread ran on, to its next wait or into a call made after the line. On macOS, Linux and Windows arm64, with
// .NET 10.0.16 and 11.0.1, about once in 100 to 800 sessions of many threads passing one breakpoint. Why: when the runtime stops the program
// for the debugger it can pass a thread over without marking it to be held (probe 181: the runtime's own log; Thread::SysStartSuspendForDebug
// reads the thread's mode twice, and a thread that changes mode between the reads gets no mark). That thread runs on while the others stand.
// So the frame the hit came in is gone when the hit is judged, and what a breakpoint's policy would read in it cannot be read (WithoutItsFrame).
//
// It is judged by the method, not by the place in it. Measured 2026-12-30 on macOS arm64, over DrHook's integration suite with its targets
// on .NET 10 and on .NET 11: of 1,348 hits judged, none was away from its method; in the 1,332 of breakpoints at an IL offset, the newest
// frame stood at that very offset; the other 16 were a step's breakpoints in compiled code, whose offset is not an IL offset. So the
// offset could be asked for too. It is not, until that is measured on the other platforms: the anomaly carries both offsets.

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

/// <summary>Where a thread stands, against the method of the breakpoint whose hit was told for it.</summary>
internal enum HitThreadStands
{
    /// <summary>Its newest frame runs the breakpoint's method: what a hit is.</summary>
    AtTheBreakpoint,

    /// <summary>A frame of it runs the breakpoint's method, and every frame above that one is the runtime's own, none a method's.</summary>
    UnderTheRuntimesFrames,

    /// <summary>A frame of it runs the breakpoint's method, below a frame of another method.</summary>
    InACallFromTheMethod,

    /// <summary>No frame of it runs the breakpoint's method, among those walked.</summary>
    OutsideTheMethod,
}

/// <summary>What a breakpoint does at a hit whose thread has left the breakpoint: <see cref="HitThread.WithoutItsFrame"/>.
/// <see cref="NotEvaluated"/> is what a stop says of the policy's parts that were not asked, with a leading space; empty when all were.</summary>
internal readonly record struct HitWithoutItsFrame(bool Stops, bool LogsItsMessageAsNotRendered, string NotEvaluated);

internal static class HitThread
{
    /// <summary>What a breakpoint with <paramref name="policy"/> does at a hit whose thread has left the breakpoint, so that its newest
    /// frame is not the one the hit came in. Nothing that reads the frame is asked, and everything else is done as at any hit:
    /// <list type="bullet">
    /// <item>A condition reads the frame, so whether it held is not known: the hit stops and says so. It is not counted as a match, and
    /// neither the hit count gate nor the message is asked, since both follow the condition.</item>
    /// <item>Without a condition every hit is a match: <paramref name="countMatch"/> counts it and the hit count gate judges it as ever.</item>
    /// <item>A message reads the frame: the log says that the hit came and that its message was not rendered, so a logpoint has one
    /// record for each hit, and runs on.</item>
    /// <item>It stops where the policy suspends, as ever.</item>
    /// </list></summary>
    public static HitWithoutItsFrame WithoutItsFrame(BreakpointPolicy? policy, Func<int> countMatch)
    {
        if (policy is null) return new(Stops: true, LogsItsMessageAsNotRendered: false, "");
        if (policy.Condition is not null)
            return new(Stops: true, LogsItsMessageAsNotRendered: false,
                policy.HitCount is null && policy.LogMessage is null
                    ? " Its condition was not evaluated: it reads the newest frame."
                    : " Its condition was not evaluated: it reads the newest frame. What follows the condition was not asked either.");
        int match = countMatch();
        if (policy.HitCount is { } gate && !gate.Admits(match)) return new(Stops: false, LogsItsMessageAsNotRendered: false, "");
        bool stops = policy.Suspend != SuspendPolicy.None;
        return new(stops, LogsItsMessageAsNotRendered: policy.LogMessage is not null,
            stops && policy.LogMessage is not null ? " Its message was not rendered: it reads the newest frame." : "");
    }

    /// <summary>Where a thread with <paramref name="frames"/>, newest first as <see cref="Frames.WalkManagedFrames"/> gives them, stands
    /// against the method <paramref name="token"/> of the module <paramref name="modulePath"/>. <paramref name="above"/> is how many
    /// frames it has above its newest frame of that method; all of them when it has none.</summary>
    public static HitThreadStands WhereItStands(IReadOnlyList<FrameInfo> frames, string modulePath, int token, out int above)
    {
        bool underAMethod = false;
        for (above = 0; above < frames.Count; above++)
        {
            if (frames[above].Token == token && frames[above].ModulePath == modulePath)
                return underAMethod ? HitThreadStands.InACallFromTheMethod : above == 0 ? HitThreadStands.AtTheBreakpoint : HitThreadStands.UnderTheRuntimesFrames;
            if (frames[above].ModulePath.Length > 0) underAMethod = true; // a frame of the runtime's own names no module
        }
        return HitThreadStands.OutsideTheMethod;
    }

    /// <summary>What a stop says of a thread that does not stand at the breakpoint its hit was told for: what its frames show, and
    /// nothing of why. <paramref name="method"/> is the breakpoint's, and <paramref name="above"/> as
    /// <see cref="WhereItStands"/> gave it.</summary>
    public static string Says(HitThreadStands stands, int threadId, string method, IReadOnlyList<FrameInfo> frames, int above)
    {
        string whose = $"Thread {threadId}, whose hit this is,";
        string newest = frames.Count == 0 ? "has no frame" : $"is in {frames[0].Method}";
        string count = $"{above} frame{(above == 1 ? "" : "s")}";
        return stands switch
        {
            HitThreadStands.UnderTheRuntimesFrames => $"{whose} is in {method}, the breakpoint's method, under {count} of the runtime's own.",
            HitThreadStands.InACallFromTheMethod => $"{whose} does not stand at the breakpoint: it {newest}, {count} above {method}, the breakpoint's method.",
            _ when frames.Count == 0 => $"{whose} does not stand at the breakpoint: it has no frame.",
            _ => $"{whose} does not stand at the breakpoint: it {newest}, and none of its frames runs {method}, the breakpoint's method.",
        };
    }
}
