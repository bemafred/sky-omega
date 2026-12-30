using System.Collections.Generic;
using SkyOmega.DrHook.Engine.Interop;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

/// <summary>Where the thread of a breakpoint's hit stands, against the breakpoint's method (<see cref="HitThread"/>). In each case the
/// breakpoint is in <c>Laps.Rest</c>, token 0x06000005 of <c>/app/Laps.dll</c>, and the frames are written newest first: a method as
/// its name, <c>[external]</c> for a frame of the runtime's own, which names no module, and <c>Other.Rest</c> for a method of the same
/// token in another module.</summary>
public sealed class HitThreadTests
{
    [Theory]
    // What a hit is: the thread's newest frame runs the method.
    [InlineData("Laps.Rest Laps.OnAThread", nameof(HitThreadStands.AtTheBreakpoint), 0)]
    [InlineData("Laps.Rest Laps.Rest Laps.OnAThread", nameof(HitThreadStands.AtTheBreakpoint), 0)]                    // a recursion: the newest call of it
    // The method's frame is there, with only the runtime's frames above it.
    [InlineData("[external] Laps.Rest Laps.OnAThread", nameof(HitThreadStands.UnderTheRuntimesFrames), 1)]
    [InlineData("[external] [external] Laps.Rest", nameof(HitThreadStands.UnderTheRuntimesFrames), 2)]
    // The method has called on: another method's frame is above its own, as when the thread sleeps in a call the next statement made.
    [InlineData("Thread.Sleep Laps.Rest Laps.OnAThread", nameof(HitThreadStands.InACallFromTheMethod), 1)]
    [InlineData("[external] Thread.Sleep Laps.Rest Laps.OnAThread", nameof(HitThreadStands.InACallFromTheMethod), 2)]
    [InlineData("Thread.Sleep [external] Laps.Rest", nameof(HitThreadStands.InACallFromTheMethod), 2)]
    // The method is left, or was never entered.
    [InlineData("Laps.OnAThread", nameof(HitThreadStands.OutsideTheMethod), 1)]
    [InlineData("[external]", nameof(HitThreadStands.OutsideTheMethod), 1)]
    [InlineData("", nameof(HitThreadStands.OutsideTheMethod), 0)]                                                      // a thread with no frame
    [InlineData("Other.Rest Laps.OnAThread", nameof(HitThreadStands.OutsideTheMethod), 2)]                             // the same token in another module is another method
    public void WhereItStands_IsReadFromTheFramesAboveTheMethods(string newestFirst, string stands, int above)
    {
        var frames = new List<FrameInfo>();
        foreach (string name in newestFirst.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
            frames.Add(name switch
            {
                "[external]" => new FrameInfo("[external]", "", 0, -1),
                "Laps.Rest" => new FrameInfo("Laps.Rest", "/app/Laps.dll", 0x06000005, 12),
                "Other.Rest" => new FrameInfo("Other.Rest", "/app/Other.dll", 0x06000005, 12),
                "Laps.OnAThread" => new FrameInfo("Laps.OnAThread", "/app/Laps.dll", 0x06000004, 30),
                _ => new FrameInfo(name, "/dotnet/System.Private.CoreLib.dll", 0x06001234, 3),
            });

        HitThreadStands found = HitThread.WhereItStands(frames, "/app/Laps.dll", 0x06000005, out int framesAbove);

        Assert.Equal(stands, found.ToString());
        Assert.Equal(above, framesAbove);
    }

    [Fact]
    public void AThreadUnderTheRuntimesFrames_IsSaidToBeInTheMethod()
    {
        List<FrameInfo> frames = [new("[external]", "", 0, -1), new("Laps.Rest", "/app/Laps.dll", 0x06000005, 12)];

        string said = HitThread.Says(HitThreadStands.UnderTheRuntimesFrames, 7, "Laps.Rest", frames, 1);

        Assert.Equal("Thread 7, whose hit this is, is in Laps.Rest, the breakpoint's method, under 1 frame of the runtime's own.", said);
    }

    [Fact]
    public void AThreadInACallFromTheMethod_IsSaidNotToStandAtTheBreakpoint_WithWhereItIs()
    {
        List<FrameInfo> frames = [new("[external]", "", 0, -1), new("Thread.Sleep", "/dotnet/System.Private.CoreLib.dll", 0x06001234, 3), new("Laps.Rest", "/app/Laps.dll", 0x06000005, 12)];

        string said = HitThread.Says(HitThreadStands.InACallFromTheMethod, 7, "Laps.Rest", frames, 2);

        Assert.Equal("Thread 7, whose hit this is, does not stand at the breakpoint: it is in [external], 2 frames above Laps.Rest, the breakpoint's method.", said);
    }

    [Fact]
    public void AThreadOutsideTheMethod_IsSaidToRunItInNoFrame()
    {
        List<FrameInfo> frames = [new("Laps.OnAThread", "/app/Laps.dll", 0x06000004, 30)];

        string said = HitThread.Says(HitThreadStands.OutsideTheMethod, 7, "Laps.Rest", frames, 1);

        Assert.Equal("Thread 7, whose hit this is, does not stand at the breakpoint: it is in Laps.OnAThread, and none of its frames runs Laps.Rest, the breakpoint's method.", said);
    }

    [Fact]
    public void AThreadWithNoFrame_IsSaidToHaveNone()
    {
        string said = HitThread.Says(HitThreadStands.OutsideTheMethod, 7, "Laps.Rest", [], 0);

        Assert.Equal("Thread 7, whose hit this is, does not stand at the breakpoint: it has no frame.", said);
    }
}
