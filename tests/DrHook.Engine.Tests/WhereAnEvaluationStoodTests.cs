using SkyOmega.DrHook.Engine;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

/// <summary>Where evaluated code stood when a limit went by is told by its newest methods and the one it began in. How deep in .NET's own
/// wait the thread is halted is chance, and the getter is named all the same.</summary>
public class WhereAnEvaluationStoodTests
{
    [Fact]
    public void AGetterHaltedDeepInAWaitOfDotNets_IsNamed()
    {
        string[] stood = ["Thread.SetWaitSleepJoinState", "ThreadWaitInfo.Wait", "ThreadWaitInfo.Sleep", "WaitSubsystem.Sleep", "Thread.Sleep", "Holder.get_Slow"];
        Assert.Equal("; it stood in Thread.SetWaitSleepJoinState < ThreadWaitInfo.Wait < ThreadWaitInfo.Sleep < WaitSubsystem.Sleep < … < Holder.get_Slow",
            DebugSession.StoodIn(stood));
    }

    [Fact]
    public void WhenOneMoreThanTheNewestFourIsAll_NothingIsLeftOut() =>
        Assert.Equal("; it stood in A < B < C < D < Holder.get_Slow", DebugSession.StoodIn(["A", "B", "C", "D", "Holder.get_Slow"]));

    [Fact]
    public void AGetterThatSpins_StandsInItselfAlone() => Assert.Equal("; it stood in Holder.get_Spins", DebugSession.StoodIn(["Holder.get_Spins"]));

    [Fact]
    public void NoMethodRead_SaysNothing() => Assert.Equal("", DebugSession.StoodIn([]));
}
