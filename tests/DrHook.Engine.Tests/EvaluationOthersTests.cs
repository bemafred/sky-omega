using System;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

/// <summary>What becomes of a target's other threads while an evaluation has not ended (ADR-023, <see cref="DebugSession.NextFor"/>): they stand still for
/// <see cref="DebugSession.EvalAlone"/>, then run with those at a stop standing for <see cref="DebugSession.EvalBesideStops"/>, and then all run. Each time is
/// counted from when they came to stand so. The times are given in milliseconds.</summary>
public sealed class EvaluationOthersTests
{
    [Theory]
    // Standing still: nothing changes until the time alone is over, and then the others run and those at a stop stand.
    [InlineData(nameof(DebugSession.Others.StandStill), 0, null)]
    [InlineData(nameof(DebugSession.Others.StandStill), 199, null)]
    [InlineData(nameof(DebugSession.Others.StandStill), 200, nameof(DebugSession.Others.StandAtStops))]
    [InlineData(nameof(DebugSession.Others.StandStill), 5000, nameof(DebugSession.Others.StandAtStops))]
    // The others run and those at a stop stand: the whole time beside stops is theirs from then on. .NET can have said that the evaluated code waits when the evaluation
    // had run for a millisecond, and 200 ms after the evaluation's start they have stood so for 199 ms: the threads at a stop still stand. Until 2026-12-31 they ran
    // then, and their stops were passed over (Build and test 52957971696, macOS arm64: 4 of a test's 200 hits).
    [InlineData(nameof(DebugSession.Others.StandAtStops), 0, null)]
    [InlineData(nameof(DebugSession.Others.StandAtStops), 199, null)]
    [InlineData(nameof(DebugSession.Others.StandAtStops), 200, null)]
    [InlineData(nameof(DebugSession.Others.StandAtStops), 999, null)]
    [InlineData(nameof(DebugSession.Others.StandAtStops), 1000, nameof(DebugSession.Others.Run))]
    [InlineData(nameof(DebugSession.Others.StandAtStops), 5000, nameof(DebugSession.Others.Run))]
    // All run: nothing is left to give.
    [InlineData(nameof(DebugSession.Others.Run), 0, null)]
    [InlineData(nameof(DebugSession.Others.Run), 5000, null)]
    public void TheOthersTimeCountsFromWhenTheyCameToStandSo(string standing, int stoodForMs, string? next)
    {
        DebugSession.Others? becomes = DebugSession.NextFor(Enum.Parse<DebugSession.Others>(standing), TimeSpan.FromMilliseconds(stoodForMs), DebugSession.EvalAlone);

        Assert.Equal(next, becomes?.ToString());
    }

    [Fact]
    public void TheTwoTimesAreTheOnesTheCasesAboveAreWrittenFor()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(200), DebugSession.EvalAlone);
        Assert.Equal(TimeSpan.FromSeconds(1), DebugSession.EvalBesideStops);
    }
}
