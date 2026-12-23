using System;
using System.Linq;
using Xunit;
using SkyOmega.Mercury;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Storage;

namespace SkyOmega.Mercury.Tests.Sparql;

/// <summary>
/// SPARQL 1.1 §17.6: a function that is not a keyword of the grammar is named by an IRI ([128] iriOrFunction ::= iri
/// ArgList?), and a prefixed name is shorthand for one (§4.1.1.1). So a cast (§17.5) is a cast whatever its prefix is
/// called. Until 1.12.0 Mercury compared the text with "xsd:integer", and a function it did not know was an error value:
/// a FILTER kept no row, which reads as "nothing found".
/// </summary>
public class FunctionNameTests : IDisposable
{
    private readonly QuadStore _store;
    private readonly TempPath _testPath;

    public FunctionNameTests()
    {
        var tempPath = TempPath.Test("function-name");
        tempPath.MarkOwnership();
        _testPath = tempPath;
        _store = new QuadStore(_testPath);
        _store.BeginBatch();
        _store.AddCurrentBatched("<urn:five>", "<urn:p>", "\"5\"");
        _store.AddCurrentBatched("<urn:seven>", "<urn:p>", "\"7\"");
        _store.CommitBatch();
    }

    public void Dispose()
    {
        _store.Dispose();
        TempPath.SafeCleanup(_testPath);
    }

    [Theory]
    [InlineData("integer", "7", "\"7\"^^<http://www.w3.org/2001/XMLSchema#integer>")]
    [InlineData("decimal", "7.5", "\"7.5\"^^<http://www.w3.org/2001/XMLSchema#decimal>")]
    [InlineData("double", "7e0", "\"7\"^^<http://www.w3.org/2001/XMLSchema#double>")]
    [InlineData("float", "7e0", "\"7\"^^<http://www.w3.org/2001/XMLSchema#float>")]
    [InlineData("boolean", "true", "\"true\"^^<http://www.w3.org/2001/XMLSchema#boolean>")]
    [InlineData("string", "a", "\"a\"")]
    [InlineData("dateTime", "2026-12-23T00:00:00Z", "\"2026-12-23T00:00:00Z\"^^<http://www.w3.org/2001/XMLSchema#dateTime>")]
    public void ACast_IsNamedByItsIri(string type, string text, string expected)
    {
        var result = SparqlEngine.Query(_store, $$"""
            PREFIX xsd: <http://www.w3.org/2001/XMLSchema#>
            PREFIX x: <http://www.w3.org/2001/XMLSchema#>
            PREFIX : <http://www.w3.org/2001/XMLS>
            SELECT ?usual ?other ?split ?full WHERE {
              BIND(xsd:{{type}}("{{text}}") AS ?usual)
              BIND(x:{{type}} ("{{text}}") AS ?other)
              BIND(:chema\#{{type}}("{{text}}") AS ?split)
              BIND(<http://www.w3.org/2001/XMLSchema#{{type}}>("{{text}}") AS ?full)
            }
            """, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var row = Assert.Single(result.Rows!);
        Assert.Equal((expected, expected, expected, expected), (row["usual"], row["other"], row["split"], row["full"]));
    }

    [Theory]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o FILTER(x:integer(?o) > 6) }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o FILTER(<http://www.w3.org/2001/XMLSchema#integer>(?o) > 6) }")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o } ORDER BY DESC(x:integer(?o)) LIMIT 1")]
    [InlineData("SELECT ?s WHERE { ?s <urn:p> ?o } GROUP BY ?s HAVING(SUM(x:integer(?o)) > 6)")]
    public void ACastUnderAnotherPrefix_AnswersAsUnderXsd(string query)
    {
        var result = SparqlEngine.Query(_store, "PREFIX x: <http://www.w3.org/2001/XMLSchema#> " + query, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("<urn:seven>", Assert.Single(result.Rows!)["s"]);
    }

    [Theory]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(xsd:interger(?o) = 5) }", "xsd:interger")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(xsd:INTEGER(?o) = 5) }", "xsd:INTEGER")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(ex:integer(?o) = 5) }", "ex:integer")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(<urn:f>(?o) = 5) }", "<urn:f>")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER ex:f(?o, 1, 2) }", "ex:f")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER ex:f() }", "ex:f")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(STRLENGTH(?o) = 1) }", "STRLENGTH")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(!ex:f(?o)) }", "ex:f")]
    [InlineData("SELECT ?x WHERE { ?s ?p ?o BIND(COALESCE(ex:f(?o), 1) AS ?x) }", "ex:f")]
    [InlineData("SELECT (ex:f(?o) AS ?x) WHERE { ?s ?p ?o }", "ex:f")]
    [InlineData("SELECT (COUNT(ex:f(?o)) AS ?x) WHERE { ?s ?p ?o }", "ex:f")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o } GROUP BY ?s HAVING(ex:f(COUNT(?o)))", "ex:f")]
    [InlineData("SELECT ?x WHERE { ?s ?p ?o } GROUP BY (ex:f(?o) AS ?x)", "ex:f")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o } ORDER BY ex:f(?o)", "ex:f")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o } ORDER BY ex:f(?o) LIMIT 1", "ex:f")]
    [InlineData("SELECT ?s (COUNT(?o) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?s ORDER BY ex:f(?n)", "ex:f")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o OPTIONAL { ?s ?q ?r FILTER(ex:f(?r)) } }", "ex:f")]
    [InlineData("SELECT ?s WHERE { ?s ?p ?o FILTER(?o = 5 || EXISTS { ?s ?q ?r FILTER(ex:f(?r)) }) }", "ex:f")]
    [InlineData("ASK { ?s ?p ?o FILTER(ex:f(?o)) }", "ex:f")]
    public void AFunctionMercuryDoesNotKnow_IsAnError(string query, string function)
    {
        var result = SparqlEngine.Query(_store,
            "PREFIX xsd: <http://www.w3.org/2001/XMLSchema#> PREFIX ex: <http://example.org/> " + query,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success, $"answered with {result.Rows?.Count ?? 0} rows: {query}");
        Assert.StartsWith($"Unknown function '{function}'", result.ErrorMessage);
    }

    [Fact]
    public void XsdDeclaredAsAnotherNamespace_NamesNoCast()
    {
        var result = SparqlEngine.Query(_store,
            "PREFIX xsd: <http://example.org/> SELECT ?s WHERE { ?s ?p ?o FILTER(xsd:integer(?o) = 5) }",
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.StartsWith("Unknown function 'xsd:integer'", result.ErrorMessage);
    }

    [Theory]
    [InlineData("SELECT ((MIN(?o) + MAX(?o)) / 2 AS ?n) WHERE { ?s ?p ?v BIND(STRLEN(?v) + 5 AS ?o) }", "\"6.0\"^^<http://www.w3.org/2001/XMLSchema#decimal>")]
    [InlineData("SELECT (STR(?p) AS ?y) (COUNT(?y) AS ?n) WHERE { ?s ?p ?o } GROUP BY ?p", "\"0\"^^<http://www.w3.org/2001/XMLSchema#integer>")]
    public void TheSelectExpressionsOfAGroupedQuery_AreEvaluatedForTheGroupsOnly(string query, string expected)
    {
        // §18.2.4.4: after grouping, so an aggregate is known where they are evaluated, and does not see their variables
        var result = SparqlEngine.Query(_store, query, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expected, Assert.Single(result.Rows!)["n"]);
    }

    [Fact]
    public void AFunctionMercuryDoesNotKnow_InAnUpdate_IsAnErrorAndWritesNothing()
    {
        var result = SparqlEngine.Update(_store,
            "PREFIX ex: <http://example.org/> INSERT { ?s <urn:q> ?x } WHERE { ?s <urn:p> ?o BIND(ex:f(?o) AS ?x) }",
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.StartsWith("Unknown function 'ex:f'", result.ErrorMessage);
        var after = SparqlEngine.Query(_store, "SELECT ?s WHERE { ?s ?p ?o }", TestContext.Current.CancellationToken);
        Assert.Equal(2, after.Rows!.Count);
    }

    [Theory]
    [InlineData("text:match(?o, \"7\")")]
    [InlineData("TEXT:match (?o, \"7\")")]
    [InlineData("match(?o, \"7\")")]
    [InlineData("StrLen(?o) = 1 && ?s = <urn:seven>")]
    public void AFunctionWithoutAnIri_IsKnownByItsName(string expression)
    {
        var result = SparqlEngine.Query(_store, $"SELECT ?s WHERE {{ ?s ?p ?o FILTER({expression}) }}", TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("<urn:seven>", Assert.Single(result.Rows!)["s"]);
    }
}
