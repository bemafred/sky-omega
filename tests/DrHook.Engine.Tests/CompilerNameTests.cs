// The names that the C# compiler makes, as its GeneratedNames.cs writes them, and an author's names that begin alike.

using SkyOmega.DrHook.Engine;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

public sealed class CompilerNameTests
{
    [Theory]
    [InlineData("<>4__this", CompilerName.This, "", 0)]
    [InlineData("<said>5__2", CompilerName.Local, "said", 2)]
    [InlineData("CS$<>8__locals0", CompilerName.HoldsClosure, "", 0)]
    [InlineData("<>8__1", CompilerName.HoldsClosure, "", 1)]
    [InlineData("<>c__DisplayClass5_1", CompilerName.Closure, "", 0)]
    [InlineData("<>c", CompilerName.Closure, "", 0)]
    [InlineData("<SellAsync>d__3", CompilerName.StateMachine, "SellAsync", 3)]
    [InlineData("<<Main>$>d__0", CompilerName.StateMachine, "<Main>$", 0)]
    [InlineData("<<SoonAsync>b__0>d", CompilerName.StateMachine, "<SoonAsync>b__0", 0)]
    [InlineData("<>h__TransparentIdentifier0", CompilerName.QueryVariables, "", 0)]
    [InlineData("<Total>i__Field", CompilerName.AnonymousProperty, "Total", 0)]
    [InlineData("<<>h__TransparentIdentifier0>i__Field", CompilerName.AnonymousProperty, "<>h__TransparentIdentifier0", 0)]
    [InlineData("<Name>k__BackingField", CompilerName.AutoProperty, "Name", 0)]
    [InlineData("<name>P", CompilerName.PrimaryParameter, "name", 0)]
    public void ANameOfTheCompilers_IsReadForWhatItWasMadeFor(string name, char kind, string of, int number) =>
        Assert.Equal(new CompilerName(kind, of, number), CompilerName.Parse(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("said")]
    [InlineData("List<int>")]
    [InlineData("<Main>$")]
    [InlineData("<>")]
    [InlineData("<said")]
    [InlineData("CS$")]
    public void AnyOtherName_IsAnAuthors(string? name) => Assert.Null(CompilerName.Parse(name));
}
