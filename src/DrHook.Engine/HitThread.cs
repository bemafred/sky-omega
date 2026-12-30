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
// What is not known: whether the thread had gone on from the breakpoint before the hit was told, or stood there under frames of the
// runtime's own. The two look different in the thread's frames, and this names which it is.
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

internal static class HitThread
{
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
