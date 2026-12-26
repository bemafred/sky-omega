using System.Linq;
using SkyOmega.DrHook.Engine.Interop;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

// A [DebuggerDisplay] template in its pieces: text as it stands, <expression>, and <expression/nq> without quotes.
public class DisplayTemplateTests
{
    [Theory]
    [InlineData("Count = {Count}", "Count = |<Count>")]
    [InlineData("{Name,nq} ({ Age , d })", "<Name/nq>| (|<Age>|)")]
    [InlineData(@"\{ X = {X} }", "{ X = |<X>| }")]
    [InlineData(@"\{{Id}\}", "{|<Id>|}")]
    [InlineData("{Text(),nq}", "<Text()/nq>")]
    [InlineData("{Value,h}", "<Value,h>")]   // a format not known stays with the expression, for which no member is found
    [InlineData("{Get(1, 2)}", "<Get(1, 2)>")]
    [InlineData("no end {Name", "no end {Name")]
    [InlineData(@"C:\dir", @"C:\dir")]
    [InlineData("", "")]
    public void ATemplate_IsTakenApart(string template, string pieces)
        => Assert.Equal(pieces, string.Join("|", DisplayInspector.Pieces(template).Select(p => p.IsExpression ? $"<{p.Text}{(p.WithoutQuotes ? "/nq" : "")}>" : p.Text)));
}
