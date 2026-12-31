#!/usr/bin/env -S dotnet
#:project ../../../src/Mercury/Mercury.csproj
#:property TargetFramework=net10.0
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
// What the statistics cost (ADR-072 D3, Q1): the quads a store asserts now are counted by one walk of its first index,
// the walk that lists the named graphs. On a Graph store and on a Cognitive store, each with the given number of quads
// in 200 named graphs, this times, three times each:
//   the statistics:  SparqlEngine.GetStatistics, which makes the walk and reads the held count from the file's header;
//   COUNT(*):        the same number asked for with SPARQL.
// It then deletes every second quad and times both again: the quads halve, and what is held stays.
//
//   dotnet run -c Release tools/probes/what-the-statistics-count/the-walk-and-the-count.cs -- <an empty directory> 2000000
using System.Diagnostics;
using SkyOmega.Mercury;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Storage;

var root = args[0];
var quads = int.Parse(args[1]);
foreach (var profile in new[] { StoreProfile.Graph, StoreProfile.Cognitive })
{
    var dir = Path.Combine(root, profile.ToString());
    Directory.CreateDirectory(dir);
    using var store = new QuadStore(dir, null, null, new StorageOptions { Profile = profile, MinimumFreeDiskSpace = 0 });
    var sw = Stopwatch.StartNew();
    for (var done = 0; done < quads;)
    {
        store.BeginBatch();
        for (var i = 0; i < 100_000 && done < quads; i++, done++)
            store.AddCurrentBatched($"<urn:s:{done / 10}>", $"<urn:p:{done % 10}>", $"\"value {done}\"", $"<urn:g:{done % 200}>");
        store.CommitBatch();
    }
    Console.WriteLine($"{profile}: wrote {quads:N0} quads in {sw.Elapsed.TotalSeconds:F1} s");

    void Measure(string when)
    {
        for (var run = 0; run < 3; run++)
        {
            sw.Restart();
            var statistics = SparqlEngine.GetStatistics(store);
            var walk = sw.Elapsed;
            sw.Restart();
            var count = SparqlEngine.Query(store, "SELECT (COUNT(*) AS ?n) WHERE { GRAPH ?g { ?s ?p ?o } }");
            var n = count.Rows is { Count: > 0 } rows ? string.Join(",", rows[0].Values) : count.ErrorMessage;
            Console.WriteLine($"  {when}: the statistics say {statistics.QuadCount:N0} quads, {statistics.HeldCount:N0} held, " +
                              $"{statistics.NamedGraphs.Count} graphs in {walk.TotalMilliseconds:F0} ms; " +
                              $"COUNT(*) says {n} in {sw.Elapsed.TotalMilliseconds:F0} ms");
        }
    }
    Measure("after the writes");
    sw.Restart();
    for (var done = 0; done < quads;)
    {
        store.BeginBatch();
        for (var i = 0; i < 100_000 && done < quads; i++, done += 2)
            store.DeleteCurrentBatched($"<urn:s:{done / 10}>", $"<urn:p:{done % 10}>", $"\"value {done}\"", $"<urn:g:{done % 200}>");
        store.CommitBatch();
    }
    Console.WriteLine($"  deleted every second quad in {sw.Elapsed.TotalSeconds:F1} s");
    Measure("after the deletes");
}
