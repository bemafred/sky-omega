using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Sparql.Protocol;
using SkyOmega.Mercury.Sparql.Tool;
using SkyOmega.Mercury.Storage;
using SkyOmega.Mercury.Tests.Fixtures;
using SkyOmega.Mercury.Tests.Repl;
using Xunit;
using SparqlToolLib = SkyOmega.Mercury.Sparql.Tool.SparqlTool;

namespace SkyOmega.Mercury.Tests.Storage;

/// <summary>
/// ADR-072: the statistics say two numbers. The quads are what the store asserts now, the number of quads a query for
/// everything returns (D1). The held count is the entries the store holds, which a delete does not take away (D2): on
/// a Cognitive store every period, on a Graph or Minimal store every fact. A store whose quads were all deleted says 0
/// quads and holds what it held. The quads are counted by one walk of the store's first index, which also gives the
/// named graphs (D3); a Reference store lists its graphs by a seek for each and walks nothing (D4). <c>:stats</c>, the
/// <c>/status</c> answer and mercury-sparql's <c>.count</c> say the same numbers (D5).
///
/// Each test opens its own store directory and states its sequence inline.
/// </summary>
public class WhatTheStatisticsCountTests : IDisposable
{
    private const string P = "<urn:counts:p>";
    private const string G = "<urn:counts:g>";

    private readonly string _root;

    public WhatTheStatisticsCountTests()
    {
        var tempPath = TempPath.Test("what-the-statistics-count");
        tempPath.MarkOwnership();
        _root = tempPath;
    }

    public void Dispose() => TempPath.SafeCleanup(_root);

    /// <summary>The rows a query for everything returns: the default graph's quads, and every named graph's.</summary>
    private static int RowsOfEverything(QuadStore store, bool hasNamedGraphs)
    {
        var ct = TestContext.Current.CancellationToken;
        var rows = SparqlEngine.Query(store, "SELECT ?s ?p ?o WHERE { ?s ?p ?o }", ct).Rows!.Count;
        if (hasNamedGraphs)
            rows += SparqlEngine.Query(store, "SELECT ?g ?s ?p ?o WHERE { GRAPH ?g { ?s ?p ?o } }", ct).Rows!.Count;
        return rows;
    }

    [Theory]
    [InlineData(StoreProfile.Graph, true)]
    [InlineData(StoreProfile.Minimal, false)]
    public void AStoreOfFactStates_CountsWhatIsAssertedNow_AndHoldsEveryFact(StoreProfile profile, bool hasNamedGraphs)
    {
        var dir = Path.Combine(_root, profile.ToString());
        Directory.CreateDirectory(dir);
        using var store = new QuadStore(dir, null, null, new StorageOptions { Profile = profile });

        // Three facts in the default graph and, where the profile has graphs, one in a named graph.
        store.AddCurrent("<urn:counts:a>", P, "\"1\"");
        store.AddCurrent("<urn:counts:b>", P, "\"2\"");
        store.AddCurrent("<urn:counts:c>", P, "\"3\"");
        if (hasNamedGraphs) store.AddCurrent("<urn:counts:d>", P, "\"4\"", G);
        var facts = hasNamedGraphs ? 4 : 3;

        var written = SparqlEngine.GetStatistics(store);
        Assert.Equal(facts, written.QuadCount);
        Assert.Equal(facts, written.HeldCount);
        Assert.Equal(facts, RowsOfEverything(store, hasNamedGraphs));

        // A retracted fact is not a quad any more, and it is still held.
        Assert.True(store.DeleteCurrent("<urn:counts:b>", P, "\"2\""));
        var retracted = SparqlEngine.GetStatistics(store);
        Assert.Equal(facts - 1, retracted.QuadCount);
        Assert.Equal(facts, retracted.HeldCount);
        Assert.Equal(facts - 1, RowsOfEverything(store, hasNamedGraphs));

        // Asserted again it is the same fact in a later state: a quad again, and no more is held than before.
        store.AddCurrent("<urn:counts:b>", P, "\"2\"");
        var again = SparqlEngine.GetStatistics(store);
        Assert.Equal(facts, again.QuadCount);
        Assert.Equal(facts, again.HeldCount);

        // With every fact retracted the store asserts nothing, and holds what it held.
        Assert.True(store.DeleteCurrent("<urn:counts:a>", P, "\"1\""));
        Assert.True(store.DeleteCurrent("<urn:counts:b>", P, "\"2\""));
        Assert.True(store.DeleteCurrent("<urn:counts:c>", P, "\"3\""));
        if (hasNamedGraphs) Assert.True(store.DeleteCurrent("<urn:counts:d>", P, "\"4\"", G));
        var emptied = SparqlEngine.GetStatistics(store);
        Assert.Equal(0, emptied.QuadCount);
        Assert.Equal(facts, emptied.HeldCount);
        Assert.Equal(0, RowsOfEverything(store, hasNamedGraphs));
        Assert.Empty(emptied.NamedGraphs);
    }

    [Fact]
    public void ACognitiveStore_CountsWhatIsRememberedNow_AndHoldsEveryPeriod()
    {
        // Each write has a clock reading of its own, so each memorizing and forgetting is a period's start or end.
        var clock = new SuppliedClock { Reading = new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var dir = Path.Combine(_root, "cognitive");
        Directory.CreateDirectory(dir);
        using var store = new QuadStore(dir, null, null, new StorageOptions { Clock = clock });

        store.AddCurrent("<urn:counts:a>", P, "\"1\"");
        store.AddCurrent("<urn:counts:b>", P, "\"2\"", G);
        var memorized = SparqlEngine.GetStatistics(store);
        Assert.Equal(2, memorized.QuadCount);
        Assert.Equal(2, memorized.HeldCount);

        // Forgotten: one quad fewer, and the period stays.
        clock.Reading = clock.Reading.AddSeconds(1);
        Assert.True(store.DeleteCurrent("<urn:counts:b>", P, "\"2\"", G));
        var forgotten = SparqlEngine.GetStatistics(store);
        Assert.Equal(1, forgotten.QuadCount);
        Assert.Equal(2, forgotten.HeldCount);
        Assert.Equal(1, RowsOfEverything(store, hasNamedGraphs: true));
        Assert.Empty(forgotten.NamedGraphs);

        // Memorized again: the fact is one quad, and it has two periods.
        clock.Reading = clock.Reading.AddSeconds(1);
        store.AddCurrent("<urn:counts:b>", P, "\"2\"", G);
        var again = SparqlEngine.GetStatistics(store);
        Assert.Equal(2, again.QuadCount);
        Assert.Equal(3, again.HeldCount);
        Assert.Equal(2, RowsOfEverything(store, hasNamedGraphs: true));
        Assert.Equal([G], again.NamedGraphs);
    }

    [Fact]
    public void TheNamedGraphsOfTheStatistics_AreThoseThatHoldAQuadNow_EachOnce()
    {
        var dir = Path.Combine(_root, "graphs");
        Directory.CreateDirectory(dir);
        using var store = new QuadStore(dir, null, null, new StorageOptions { Profile = StoreProfile.Graph });

        store.AddCurrent("<urn:counts:a>", P, "\"1\"");                       // the default graph is not a named one
        store.AddCurrent("<urn:counts:a>", P, "\"1\"", "<urn:counts:g1>");
        store.AddCurrent("<urn:counts:b>", P, "\"2\"", "<urn:counts:g1>");
        store.AddCurrent("<urn:counts:a>", P, "\"1\"", "<urn:counts:g2>");
        store.AddCurrent("<urn:counts:a>", P, "\"1\"", "<urn:counts:g3>");
        Assert.True(store.DeleteCurrent("<urn:counts:a>", P, "\"1\"", "<urn:counts:g2>"));   // g2 holds no quad now

        var statistics = SparqlEngine.GetStatistics(store);

        Assert.Equal(4, statistics.QuadCount);
        Assert.Equal(5, statistics.HeldCount);
        var listed = new List<string>(statistics.NamedGraphs);
        listed.Sort(StringComparer.Ordinal);
        Assert.Equal(["<urn:counts:g1>", "<urn:counts:g3>"], listed);
        var byTheListing = new List<string>(SparqlEngine.GetNamedGraphs(store));
        byTheListing.Sort(StringComparer.Ordinal);
        Assert.Equal(listed, byTheListing);
    }

    /// <summary>
    /// A Reference store with 250 quads in the default graph and 250 in each of three named graphs: 1,000 quads, which
    /// is more than one page of its index holds.
    /// </summary>
    private async Task<QuadStore> AReferenceStoreOfAThousandQuads(string name)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        var quads = new StringBuilder();
        for (var i = 0; i < 250; i++)
        {
            quads.Append($"<urn:counts:s{i}> {P} \"{i}\" .\n");
            foreach (var graph in new[] { "one", "two", "three" })
                quads.Append($"<urn:counts:s{i}> {P} \"{i}\" <urn:counts:{graph}> .\n");
        }
        var store = new QuadStore(dir, null, null, new StorageOptions { Profile = StoreProfile.Reference, BulkMode = true });
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(quads.ToString()));
        Assert.Equal(1000, await RdfEngine.LoadStreamingAsync(store, source, RdfFormat.NQuads));
        store.FlushToDisk();
        return store;
    }

    [Fact]
    public async Task AReferenceStore_ListsItsGraphs_ByOneReadForEach_AndCountsItsEntries()
    {
        using var store = await AReferenceStoreOfAThousandQuads("reference");

        // The listing itself, with what it cost: one row read for each of the three graphs, not the thousand quads.
        var listed = new List<string>();
        store.AcquireReadLock();
        long rowsRead;
        try
        {
            var graphs = store.GetNamedGraphs();
            while (graphs.MoveNext())
                listed.Add(graphs.Current.ToString());
            rowsRead = graphs.RowsRead;
        }
        finally
        {
            store.ReleaseReadLock();
        }
        listed.Sort(StringComparer.Ordinal);
        Assert.Equal(["<urn:counts:one>", "<urn:counts:three>", "<urn:counts:two>"], listed);
        Assert.Equal(3, rowsRead);

        // A Reference store deletes nothing: its quads are its entries.
        var statistics = SparqlEngine.GetStatistics(store);
        Assert.Equal(1000, statistics.QuadCount);
        Assert.Equal(1000, statistics.HeldCount);
        Assert.Equal(3, statistics.NamedGraphs.Count);
        Assert.Equal(1000, RowsOfEverything(store, hasNamedGraphs: true));
    }

    [Fact]
    public async Task AReferenceStore_AnswersStatus_AndItsReplListsItsGraphs()
    {
        using var store = await AReferenceStoreOfAThousandQuads("reference-status");

        using var server = new SparqlHttpServer(store, "http://localhost:0/");
        server.Start();
        using var client = new HttpClient();
        using var response = await client.GetAsync(server.BaseUris[0] + "status", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var status = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Reference", status.RootElement.GetProperty("profile").GetString());
        Assert.Equal(1000, status.RootElement.GetProperty("quads").GetInt64());
        Assert.Equal(1000, status.RootElement.GetProperty("held").GetInt64());
        Assert.Equal(3, status.RootElement.GetProperty("graphCount").GetInt32());

        var graphs = TestSessionHelper.CreateSession(store).Execute(":graphs");
        Assert.True(graphs.Success);
        Assert.Contains("<urn:counts:two>", graphs.Message);
    }

    [Fact]
    public async Task StatusAndStats_SayZeroQuads_AndWhatIsHeld_OfAStoreWhoseQuadsWereDeleted()
    {
        // What was seen on a served Graph store: two quads written and deleted again, "2 quads", and no row to any query.
        var dir = Path.Combine(_root, "emptied");
        Directory.CreateDirectory(dir);
        using var store = new QuadStore(dir, null, null, new StorageOptions { Profile = StoreProfile.Graph });
        store.AddCurrent("<urn:counts:a>", P, "\"1\"");
        store.AddCurrent("<urn:counts:a>", P, "\"2\"");
        Assert.True(store.DeleteCurrent("<urn:counts:a>", P, "\"1\""));
        Assert.True(store.DeleteCurrent("<urn:counts:a>", P, "\"2\""));

        using var server = new SparqlHttpServer(store, "http://localhost:0/");
        server.Start();
        using var client = new HttpClient();
        using var response = await client.GetAsync(server.BaseUris[0] + "status", TestContext.Current.CancellationToken);
        using var status = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, status.RootElement.GetProperty("quads").GetInt64());
        Assert.Equal(2, status.RootElement.GetProperty("held").GetInt64());

        // The REPL says both, each with the profile's own word for it.
        var stats = TestSessionHelper.CreateSession(store).Execute(":stats").Message!;
        Assert.Contains("  Quads:           0 asserted now", stats);
        Assert.Contains("  Held:            2 facts, the retracted ones too", stats);

        // mercury-sparql's count is of what a query returns.
        var output = new StringWriter();
        await SparqlToolLib.RunReplAsync(store, OutputFormat.Json, RdfFormat.NTriples, dir, output, new StringWriter(),
            new StringReader(".count\n.quit\n"));
        Assert.Contains("Store contains 0 triples", output.ToString());
    }
}
