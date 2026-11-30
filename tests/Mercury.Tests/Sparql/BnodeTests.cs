using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Sparql;

/// <summary>
/// BNODE(label) is one blank node per label within a solution, and another in every other solution: "the same blank
/// node for calls with the same simple literal within expressions for one solution mapping", and one "distinct from all
/// blank nodes created by calls to this constructor for other query solutions" (SPARQL 1.1 §17.4.2.9). The node was
/// named by one seed for the process, which only the rows of a SELECT clause's expressions moved: a BIND gave every
/// row, and every later query, the same node, so two updates that each minted BNODE("a") wrote to one node; GROUP BY
/// gave every group the same node; and a query on another thread moved the seed between two calls in one row
/// (2026-11-28, 90cb958f: 1,994 of 4,800 rows split, with 8 threads).
/// </summary>
[Collection("QuadStore")]
public class BnodeTests : PooledStoreTestBase
{
    public BnodeTests(QuadStorePoolFixture fixture) : base(fixture) { }

    [Theory]
    [InlineData("")]
    [InlineData("ORDER BY ?x")]
    [InlineData("GROUP BY ?x")]
    public void ASelectClausesExpressions_AreForOneSolution_AndEachRowIsAnother(string modifier)
    {
        var result = SparqlEngine.Query(Store,
            $"SELECT ?x (BNODE(\"a\") AS ?b) (BNODE(\"a\") AS ?c) WHERE {{ VALUES ?x {{ 1 2 3 }} }} {modifier}",
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.All(result.Rows!, row => Assert.Equal(row["b"], row["c"]));
        Assert.Equal(3, result.Rows!.Select(row => row["b"]).Distinct().Count());
    }

    [Fact]
    public void EachRowABindExtends_IsASolutionOfItsOwn()
    {
        var result = SparqlEngine.Query(Store,
            "SELECT ?x ?b WHERE { VALUES ?x { 1 2 3 } BIND(BNODE(\"a\") AS ?b) }",
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(3, result.Rows!.Select(row => row["b"]).Distinct().Count());
    }

    [Fact]
    public void TwoUpdatesThatEachMintTheSameLabel_MintTwoNodes()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = SparqlEngine.Update(Store, "INSERT { ?b <urn:p> 1 } WHERE { BIND(BNODE(\"a\") AS ?b) }", ct);
        var second = SparqlEngine.Update(Store, "INSERT { ?b <urn:p> 2 } WHERE { BIND(BNODE(\"a\") AS ?b) }", ct);
        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(second.Success, second.ErrorMessage);

        var result = SparqlEngine.Query(Store, "SELECT DISTINCT ?s WHERE { ?s <urn:p> ?o }", ct);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.Rows!.Count);
    }

    [Fact]
    public void QueriesOnOtherThreads_DoNotSplitASolution()
    {
        var ct = TestContext.Current.CancellationToken;
        int rows = 0, split = 0;

        Parallel.For(0, 8, new ParallelOptions { CancellationToken = ct }, _ =>
        {
            for (int i = 0; i < 200; i++)
            {
                var result = SparqlEngine.Query(Store,
                    "SELECT ?x (BNODE(\"a\") AS ?b) (BNODE(\"a\") AS ?c) WHERE { VALUES ?x { 1 2 3 } }", ct);
                Assert.True(result.Success, result.ErrorMessage);
                foreach (var row in result.Rows!)
                {
                    Interlocked.Increment(ref rows);
                    if (row["b"] != row["c"])
                        Interlocked.Increment(ref split);
                }
            }
        });

        Assert.Equal(4800, rows);
        Assert.Equal(0, split);
    }
}
