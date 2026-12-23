using System;
using Xunit;
using SkyOmega.Mercury;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Storage;

namespace SkyOmega.Mercury.Tests.Sparql;

/// <summary>
/// W3C SPARQL 1.1 §4.1.3: a prefixed name whose prefix is not declared is a STATIC ERROR. Mercury
/// once expanded an undefined prefix to the unchanged token, which matched no atom and returned an
/// empty (silently-wrong) result: first in patterns, and until 1.12.0 in expressions, data blocks,
/// graphs and any part no row reached. The parser refuses the text before anything runs, and
/// <c>SparqlEngine</c> surfaces it as a failed query with a clear message.
/// </summary>
public class UndefinedPrefixTests : IDisposable
{
    private readonly QuadStore _store;
    private readonly TempPath _testPath;

    public UndefinedPrefixTests()
    {
        var tempPath = TempPath.Test("undefined-prefix");
        tempPath.MarkOwnership();
        _testPath = tempPath;
        _store = new QuadStore(_testPath);
        _store.BeginBatch();
        _store.AddCurrentBatched("<urn:s>", "<urn:p>", "<urn:o>");
        _store.CommitBatch();
    }

    public void Dispose()
    {
        _store.Dispose();
        TempPath.SafeCleanup(_testPath);
    }

    [Theory]
    [InlineData("predicate", "SELECT ?s WHERE { ?s zzz:undef ?o }")]
    [InlineData("subject", "SELECT ?o WHERE { zzz:undef <urn:p> ?o }")]
    [InlineData("object", "SELECT ?s WHERE { ?s <urn:p> zzz:undef }")]
    public void UndefinedPrefix_FailsWithClearError(string position, string query)
    {
        var result = SparqlEngine.Query(_store, query, TestContext.Current.CancellationToken);
        Assert.False(result.Success, $"[{position}] an undefined prefix must error, not return empty");
        Assert.Contains("Undefined prefix", result.ErrorMessage ?? "");
    }

    [Theory]
    // expressions
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?p = zzz:undef) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(!(?p != <urn:p> && (?o = zzz:undef))) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(DATATYPE(?o) = zzz:undef) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?o = \"1\"^^zzz:undef) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?p IN (<urn:p>, zzz:undef)) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(zzz:undef(?o)) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(xsd:integer(?o) = 1) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER EXISTS { ?s zzz:undef ?x } }")]
    [InlineData("SELECT ?x WHERE { ?s ?p ?o BIND(zzz:undef AS ?x) }")]
    [InlineData("SELECT (zzz:undef AS ?x) WHERE { ?s ?p ?o }")]
    [InlineData("SELECT (SUM(IF(?p = zzz:undef, 1, 0)) AS ?n) WHERE { ?s ?p ?o }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o } GROUP BY ?s HAVING(SAMPLE(?p) = zzz:undef)")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o } ORDER BY (?p = zzz:undef)")]
    // data blocks
    [InlineData("SELECT ?t WHERE { VALUES ?t { zzz:undef } }")]
    [InlineData("SELECT ?t WHERE { VALUES (?t ?u) { (<urn:a> \"1\"^^zzz:undef) } }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o } VALUES ?p { zzz:undef }")]
    // paths
    [InlineData("SELECT ?s WHERE { ?s <urn:p>/zzz:undef ?o }")]
    [InlineData("SELECT ?s WHERE { ?s (<urn:p>|^zzz:undef)* ?o }")]
    [InlineData("SELECT ?s WHERE { ?s !(<urn:p>|zzz:undef) ?o }")]
    // a part that no row reaches
    [InlineData("SELECT ?s WHERE { ?s <urn:none> ?o . ?s zzz:undef ?x }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:none> ?o OPTIONAL { ?s zzz:undef ?x } }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o MINUS { ?s <urn:none> [ zzz:undef ?x ] } }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o . { SELECT ?s WHERE { ?s <urn:none> ( zzz:undef ) } } }")]
    // the graph, the dataset and the other query forms
    [InlineData("SELECT ?s WHERE { GRAPH zzz:undef { ?s ?p ?o } }")]
    [InlineData("SELECT ?s FROM zzz:undef WHERE { ?s ?p ?o }")]
    [InlineData("ASK { ?s ?p ?o FILTER(?p = zzz:undef) }")]
    [InlineData("DESCRIBE zzz:undef")]
    [InlineData("CONSTRUCT { ?s zzz:undef ?o } WHERE { ?s <urn:none> ?o }")]
    // straight after another token
    [InlineData("SELECT ?s WHERE { ?s ?p <urn:o>.zzz:undef ?q ?r }")]
    [InlineData("SELECT ?s WHERE { ?s ?p \"a\".zzz:undef ?q ?r }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(1-zzz:undef = 2) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?o-zzz:undef = 2) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?p=zzz:undef||?o<zzz:undef) }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?o<zzz:undef || 2>1) }")]
    // the empty prefix, and a prefix with a dot
    [InlineData("SELECT ?s WHERE { ?s <urn:none> ?o FILTER(?p = :undef) }")]
    [InlineData("PREFIX z: <urn:> SELECT ?s WHERE { ?s <urn:none> ?o FILTER(?p = z.z:undef) }")]
    public void UndefinedPrefix_WhereverTheNameStands_IsAnError(string query)
    {
        var result = SparqlEngine.Query(_store, query, TestContext.Current.CancellationToken);

        Assert.False(result.Success, $"answered with {result.Rows?.Count ?? 0} rows: {query}");
        Assert.StartsWith("Undefined prefix '", result.ErrorMessage);
    }

    [Theory]
    [InlineData("INSERT DATA { <urn:a> <urn:b> zzz:undef }")]
    [InlineData("INSERT DATA { <urn:a> <urn:b> <urn:c> } ; DELETE DATA { <urn:a> zzz:undef <urn:c> }")]
    [InlineData("INSERT { ?s <urn:q> ?o } WHERE { ?s ?p ?o FILTER(?p = zzz:undef) }")]
    [InlineData("INSERT { ?s <urn:q> zzz:undef } WHERE { ?s <urn:none> ?o }")]
    [InlineData("DELETE { ?s <urn:p> ?o } WHERE { ?s <urn:p> ?o VALUES ?o { zzz:undef } }")]
    [InlineData("DELETE WHERE { GRAPH zzz:undef { ?s ?p ?o } }")]
    [InlineData("CREATE GRAPH zzz:undef")]
    [InlineData("LOAD <file:///none.ttl> INTO GRAPH zzz:undef")]
    [InlineData("INSERT DATA { zzz:a <urn:b> <urn:c> } ; PREFIX zzz: <urn:z#> INSERT DATA { zzz:a <urn:b> <urn:c> }")]
    public void UndefinedPrefix_InAnUpdate_IsAnErrorAndNothingRuns(string update)
    {
        var result = SparqlEngine.Update(_store, update, TestContext.Current.CancellationToken);

        Assert.False(result.Success, update);
        Assert.StartsWith("Undefined prefix '", result.ErrorMessage);
        var after = SparqlEngine.Query(_store, "SELECT ?s ?p ?o WHERE { ?s ?p ?o }", TestContext.Current.CancellationToken);
        Assert.Equal("<urn:o>", Assert.Single(after.Rows!)["o"]);
    }

    [Theory]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(STR(?p) = \"urn:p\") }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(STR(?p) = '''urn:p''') } # zzz:undef")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?p = <urn:p>) }")]
    [InlineData("SELECT ?s WHERE { _:b.1 <urn:p> ?o . ?s <urn:p> ?o }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o FILTER(\"a:b\"@en-GB = \"a:b\"@en-GB && 1e3 > 1.5 && ?s!=?o) }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o FILTER(text:match(?o, \"urn\")) }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o FILTER(TEXT:match (?o, \"urn\")) }")]
    [InlineData("PREFIX z.z: <urn:> SELECT ?s WHERE { ?s z.z:p ?o FILTER(?o = z.z:o) }")]
    [InlineData("PREFIX : <urn:> SELECT ?s WHERE { ?s :p ?o VALUES ?o { :o } }")]
    [InlineData("PREFIX p: <urn:> SELECT ?s WHERE { ?s (p:p|^p:q)+ p:o }")]
    [InlineData("PREFIX p: <urn:> SELECT ?s WHERE { ?s p:p p:o. }")]
    [InlineData("PREFIX å.ä: <urn:> SELECT ?s WHERE { ?s ?p ?o FILTER(?o = å.ä:o && å.ä:o = ?o) }")]
    public void AColonThatIsNoUndefinedPrefix_IsNotAnError(string query)
    {
        var result = SparqlEngine.Query(_store, query, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("<urn:s>", Assert.Single(result.Rows!)["s"]);
    }

    [Theory]
    [InlineData("<file://C:\\Users\\me\\a.ttl>")]
    [InlineData("<file://C:\\Program Files\\a.ttl>")]
    [InlineData("<http://ex/{id}|^`>")]
    public void AnIriWithACharacterNoIriHas_IsStillReadAsWritten(string iri)
    {
        // Not an IRIREF ([139]), but Mercury has always taken it, so a store may hold it: it is no prefixed name
        var insert = SparqlEngine.Update(_store, $"INSERT DATA {{ {iri} <urn:is> {iri} }}", TestContext.Current.CancellationToken);
        Assert.True(insert.Success, insert.ErrorMessage);

        foreach (string query in new[]
        {
            $"SELECT ?s WHERE {{ ?s <urn:is> {iri} }}",
            $"SELECT ?s WHERE {{ ?s <urn:is> ?o FILTER(?o = {iri} && 1<2) }}",
            $"SELECT ?s WHERE {{ ?s <urn:is> ?o VALUES ?o {{ {iri} }} }}",
        })
        {
            var result = SparqlEngine.Query(_store, query, TestContext.Current.CancellationToken);

            Assert.True(result.Success, $"{result.ErrorMessage}: {query}");
            Assert.Equal(iri, Assert.Single(result.Rows!)["s"]);
        }
    }

    [Theory]
    [InlineData("LOAD <file://C:\\no such folder\\O'Brien.ttl> INTO GRAPH <urn:g>")]
    [InlineData("LOAD SILENT <file://C:\\no such folder\\O'Brien.ttl> ; LOAD <file://C:\\none.ttl>")]
    public void LoadOfAWindowsPath_IsNoUndefinedPrefix(string update)
    {
        var result = SparqlEngine.Update(_store, update, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.DoesNotContain("prefix", result.ErrorMessage);
    }

    [Theory]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?o<p:p || 'a>b' = \"a>b\") }")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?p=p:p && 2>1 && 1<2) }")]
    public void LessThanAndGreaterThan_AreNoIri(string query)
    {
        var result = SparqlEngine.Query(_store, "PREFIX p: <urn:> " + query, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Single(result.Rows!);
    }

    [Theory]
    [InlineData("SELECT (SUM(IF(?p = p:p, 1, 0)) AS ?n) WHERE { ?s ?p ?o }")]
    [InlineData("SELECT (COUNT(IF(?p = p:p, ?s, 1/0)) AS ?n) WHERE { ?s ?p ?o }")]
    [InlineData("SELECT (SUM(IF(?o = \"5\"^^p:t, 1, 0)) AS ?n) WHERE { ?s ?p ?o }")]
    [InlineData("SELECT (SUM(IF(?p = p:p, 1, 0)) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?s")]
    [InlineData("SELECT (SUM(IF(?p = p:p, 1, 0)) AS ?n) WHERE { { ?s ?p ?o } }")]
    [InlineData("SELECT ?n WHERE { { SELECT (SUM(IF(?p = p:p, 1, 0)) AS ?n) WHERE { ?s ?p ?o } } }")]
    [InlineData("SELECT ((SUM(IF(?p = p:p, 2, 0)) - 1) AS ?n) WHERE { ?s ?p ?o }")]
    [InlineData("SELECT (COUNT(?o) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?p HAVING(?p = p:p)")]
    [InlineData("SELECT (COUNT(?o) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?p HAVING(COUNT(?o) = 1) (SAMPLE(?p) = p:p)")]
    [InlineData("SELECT (COUNT(?o) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?p HAVING(COUNT(?o) > 0) # and\n (SAMPLE(?p) = p:p)")]
    [InlineData("SELECT ?n WHERE { { SELECT (COUNT(?o) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?p HAVING(?p = p:p) } }")]
    [InlineData("SELECT (COUNT(?o) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?p ORDER BY SUM(IF(?p = p:p, 1, 0)) OFFSET 1")]
    public void DeclaredPrefix_InAnAggregateOrHaving_StandsForItsIri(string query)
    {
        _store.AddCurrent("<urn:s>", "<urn:q>", "\"5\"^^<urn:t>");
        _store.AddCurrent("<urn:s>", "<urn:q>", "\"6\"^^<urn:t>");

        var byName = SparqlEngine.Query(_store, "PREFIX p: <urn:> " + query, TestContext.Current.CancellationToken);
        var byIri = SparqlEngine.Query(_store, query.Replace("p:p", "<urn:p>").Replace("p:t", "<urn:t>"), TestContext.Current.CancellationToken);

        Assert.True(byName.Success, byName.ErrorMessage);
        Assert.Equal("\"1\"^^<http://www.w3.org/2001/XMLSchema#integer>", Assert.Single(byIri.Rows!)["n"]);
        Assert.Equal("\"1\"^^<http://www.w3.org/2001/XMLSchema#integer>", Assert.Single(byName.Rows!)["n"]);
    }

    [Theory]
    [InlineData("p:a\\-b", "<urn:a-b>")]
    [InlineData("p:a\\,b", "<urn:a,b>")]
    [InlineData("p:a%20b", "<urn:a%20b>")]
    [InlineData("p:Malmö", "<urn:Malmö>")]
    [InlineData("p:ö.1-x", "<urn:ö.1-x>")]
    [InlineData("p:", "<urn:>")]
    public void AName_StandsForTheSameIriWhereverItStands(string name, string iri)
    {
        _store.AddCurrent("<urn:t>", "<urn:is>", iri);
        _store.AddCurrent("<urn:t>", "<urn:in>", "<urn:x>", iri);
        _store.AddCurrent("<urn:t>", "<urn:of>", $"\"1\"^^{iri}");

        foreach (string query in new[]
        {
            $"SELECT ?s WHERE {{ ?s <urn:is> {name} }}",
            $"SELECT ?s WHERE {{ ?s <urn:is> ?o FILTER(?o = {name}) }}",
            $"SELECT ?s WHERE {{ ?s <urn:is> ?o FILTER(?o IN (<urn:y>,{name})) }}",
            $"SELECT ?s WHERE {{ ?s <urn:is> ?o VALUES ?o {{ {name} }} }}",
            $"SELECT ?s WHERE {{ GRAPH {name} {{ ?s <urn:in> ?o }} }}",
            $"SELECT ?s WHERE {{ ?s <urn:of> \"1\"^^{name} }}",
            $"SELECT ?s WHERE {{ ?s <urn:of> ?o FILTER(?o = \"1\"^^{name}) }}",
            $"SELECT ?s WHERE {{ ?s <urn:of> ?o FILTER(DATATYPE(?o)={name}) }}",
        })
        {
            var result = SparqlEngine.Query(_store, "PREFIX p: <urn:> " + query, TestContext.Current.CancellationToken);

            Assert.True(result.Success, $"{result.ErrorMessage}: {query}");
            Assert.True(result.Rows!.Count == 1, $"{result.Rows.Count} rows: {query}");
        }
    }

    [Fact]
    public void DeclaredPrefix_StillResolves()
    {
        var result = SparqlEngine.Query(_store, "PREFIX p: <urn:> SELECT ?o WHERE { p:s p:p ?o }", TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Single(result.Rows!);
    }
}
