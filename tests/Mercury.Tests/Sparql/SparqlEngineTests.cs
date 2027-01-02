using System.Diagnostics;
using Canyala.Mercury.Abstractions;
using Canyala.Mercury.Storage;
using Canyala.Mercury.Tests.Fixtures;
using Xunit;

namespace Canyala.Mercury.Tests.Sparql;

[Collection("QuadStore")]
public class SparqlEngineTests : PooledStoreTestBase
{
    public SparqlEngineTests(QuadStorePoolFixture fixture) : base(fixture) { }

    private void PopulateTestData()
    {
        Store.AddCurrent("<http://ex/alice>", "<http://ex/name>", "\"Alice\"");
        Store.AddCurrent("<http://ex/alice>", "<http://ex/age>", "\"30\"^^<http://www.w3.org/2001/XMLSchema#integer>");
        Store.AddCurrent("<http://ex/bob>", "<http://ex/name>", "\"Bob\"");
        Store.AddCurrent("<http://ex/bob>", "<http://ex/age>", "\"25\"^^<http://www.w3.org/2001/XMLSchema#integer>");
        Store.AddCurrent("<http://ex/carol>", "<http://ex/name>", "\"Carol\"");
    }

    [Fact]
    public void Query_Select_ReturnsRows()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "SELECT ?s ?name WHERE { ?s <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(ExecutionResultKind.Select, result.Kind);
        Assert.NotNull(result.Variables);
        Assert.Contains("s", result.Variables);
        Assert.Contains("name", result.Variables);
        Assert.NotNull(result.Rows);
        Assert.Equal(3, result.Rows.Count);
    }

    [Fact]
    public void Query_SelectStar_ReturnsRows()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "SELECT * WHERE { ?s <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(ExecutionResultKind.Select, result.Kind);
        Assert.NotNull(result.Variables);
        Assert.NotNull(result.Rows);
        Assert.Equal(3, result.Rows.Count);
        // Variable names should be extracted via FNV-1a hash matching
        Assert.True(result.Variables.Length >= 2);
    }

    [Fact]
    public void Query_Ask_ReturnsTrue()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "ASK { <http://ex/alice> <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(ExecutionResultKind.Ask, result.Kind);
        Assert.True(result.AskResult);
    }

    [Fact]
    public void Query_Ask_ReturnsFalse()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "ASK { <http://ex/nobody> <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(ExecutionResultKind.Ask, result.Kind);
        Assert.False(result.AskResult);
    }

    [Fact]
    public void Query_Construct_ReturnsTriples()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "CONSTRUCT { ?s <http://ex/label> ?name } WHERE { ?s <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(ExecutionResultKind.Construct, result.Kind);
        Assert.NotNull(result.Triples);
        Assert.Equal(3, result.Triples.Count);
        Assert.All(result.Triples, t => Assert.Equal("<http://ex/label>", t.Predicate));
    }

    [Fact]
    public void Query_Describe_ReturnsResult()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "DESCRIBE ?s WHERE { ?s <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success, $"DESCRIBE failed: {result.ErrorMessage}");
        Assert.Equal(ExecutionResultKind.Describe, result.Kind);
        Assert.NotNull(result.Triples);
    }

    [Fact]
    public void Query_ParseError_ReturnsError()
    {
        var result = SparqlEngine.Query(Store, "SELECT * WHERE { ?s ?p }", TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(ExecutionResultKind.Error, result.Kind);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public void Query_Cancellation_ReturnsError()
    {
        PopulateTestData();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = SparqlEngine.Query(Store, "SELECT * WHERE { ?s ?p ?o }", cts.Token);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public void Query_HasTimingInfo()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "SELECT * WHERE { ?s <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.True(result.ParseTime >= TimeSpan.Zero);
        Assert.True(result.ExecutionTime >= TimeSpan.Zero);
    }

    /// <summary>
    /// A query that fails while it runs took its time running: the time is in ExecutionTime, and ParseTime has the
    /// parsing alone. The two are parts of the call, so together they are never more than it took: running time put in
    /// both would be.
    /// </summary>
    [Fact]
    public void Query_FailsWhileRunning_TheTimeItRanIsExecutionTime()
    {
        // 200 x 200 pairs are made before the count of them is over what the store allows
        var path = TempPath.Test("failed-query-times");
        path.MarkOwnership();
        try
        {
            using var store = new QuadStore(path, null, null, new StorageOptions { MaxResultRows = 39_999 });
            store.BeginBatch();
            for (int i = 0; i < 200; i++)
                store.AddCurrentBatched($"<http://ex/s{i}>", "<http://ex/p>", $"<http://ex/o{i}>");
            store.CommitBatch();
            const string query = "SELECT ?a ?b WHERE { ?a <http://ex/p> ?x . ?b <http://ex/p> ?y }";
            SparqlEngine.Query(store, query, TestContext.Current.CancellationToken); // the code is compiled by this one

            var call = Stopwatch.StartNew();
            var result = SparqlEngine.Query(store, query, TestContext.Current.CancellationToken);
            var took = call.Elapsed;

            Assert.False(result.Success);
            Assert.Contains("39", result.ErrorMessage);
            Assert.True(result.ExecutionTime > TimeSpan.Zero, "the query ran, and its ExecutionTime is zero");
            Assert.True(result.ParseTime > TimeSpan.Zero, "the query was parsed, and its ParseTime is zero");
            Assert.True(result.ParseTime + result.ExecutionTime <= took,
                $"parsing {result.ParseTime} and running {result.ExecutionTime} are more than the whole call, {took}");
        }
        finally
        {
            TempPath.SafeCleanup(path);
        }
    }

    /// <summary>A query that cannot be parsed has not run: all its time is ParseTime.</summary>
    [Fact]
    public void Query_ParseError_HasNoExecutionTime()
    {
        var result = SparqlEngine.Query(Store, "SELECT * WHERE { ?s ?p }", TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.True(result.ParseTime > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, result.ExecutionTime);
    }

    /// <summary>An update that is cancelled after it was parsed was running: that time is ExecutionTime.</summary>
    [Fact]
    public void Update_Cancelled_TheTimeItRanIsExecutionTime()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var call = Stopwatch.StartNew();
        var result = SparqlEngine.Update(Store, "INSERT DATA { <http://ex/a> <http://ex/p> \"1\" }", cancelled.Token);
        var took = call.Elapsed;

        Assert.Equal("Update cancelled", result.ErrorMessage);
        Assert.True(result.ExecutionTime > TimeSpan.Zero, "the update ran, and its ExecutionTime is zero");
        Assert.True(result.ParseTime > TimeSpan.Zero, "the update was parsed, and its ParseTime is zero");
        Assert.True(result.ParseTime + result.ExecutionTime <= took);
    }

    /// <summary>An update that cannot be parsed has not run: all its time is ParseTime.</summary>
    [Fact]
    public void Update_ParseError_HasNoExecutionTime()
    {
        var result = SparqlEngine.Update(Store, "INSERT DATAA { }", TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.True(result.ParseTime > TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, result.ExecutionTime);
    }

    [Fact]
    public void Update_InsertData_Succeeds()
    {
        var result = SparqlEngine.Update(Store, "INSERT DATA { <http://ex/dave> <http://ex/name> \"Dave\" }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.True(result.AffectedCount >= 1);

        // Verify the data was inserted
        var query = SparqlEngine.Query(Store, "ASK { <http://ex/dave> <http://ex/name> \"Dave\" }", TestContext.Current.CancellationToken);
        Assert.True(query.AskResult);
    }

    [Fact]
    public void Update_DeleteData_Succeeds()
    {
        Store.AddCurrent("<http://ex/temp>", "<http://ex/name>", "\"Temp\"");

        var result = SparqlEngine.Update(Store, "DELETE DATA { <http://ex/temp> <http://ex/name> \"Temp\" }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
    }

    [Fact]
    public void Update_ParseError_ReturnsError()
    {
        var result = SparqlEngine.Update(Store, "INSERT DATAA { <http://ex/s> <http://ex/p> \"o\" }", TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
    }

    // ADR-046: a request is a ';'-separated sequence of operations ([29] Update).
    // These tests drive the facade every production surface uses (MCP, HTTP, CLI),
    // not the library sequence methods the W3C harness calls directly.

    [Fact]
    public void Update_TwoInserts_AppliesBoth()
    {
        var result = SparqlEngine.Update(Store, "INSERT DATA { <http://ex/a> <http://ex/p> \"1\" } ; INSERT DATA { <http://ex/b> <http://ex/p> \"2\" }", TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.AffectedCount);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/a> <http://ex/p> \"1\" }", TestContext.Current.CancellationToken).AskResult);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/b> <http://ex/p> \"2\" }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_DeleteThenInsertInNamedGraph_AppliesBoth()
    {
        // The live repro from 2026-06-06 and again on zbook 2026-10-24: only the DELETE ran.
        Store.AddCurrent("<http://ex/s>", "<http://ex/status>", "\"old\"", "<http://ex/g>");

        var result = SparqlEngine.Update(Store, """
            DELETE DATA { GRAPH <http://ex/g> { <http://ex/s> <http://ex/status> "old" } } ;
            INSERT DATA { GRAPH <http://ex/g> { <http://ex/s> <http://ex/status> "new" . <http://ex/s> <http://ex/note> "x" } }
            """, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(3, result.AffectedCount);
        Assert.False(SparqlEngine.Query(Store, "ASK { GRAPH <http://ex/g> { <http://ex/s> <http://ex/status> \"old\" } }", TestContext.Current.CancellationToken).AskResult);
        Assert.True(SparqlEngine.Query(Store, "ASK { GRAPH <http://ex/g> { <http://ex/s> <http://ex/status> \"new\" } }", TestContext.Current.CancellationToken).AskResult);
        Assert.True(SparqlEngine.Query(Store, "ASK { GRAPH <http://ex/g> { <http://ex/s> <http://ex/note> \"x\" } }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_PrefixDeclaredBeforeLaterOperation_ResolvesInThatOperation()
    {
        var result = SparqlEngine.Update(Store, """
            PREFIX a: <http://ex/a/>
            INSERT DATA { a:s a:p "1" } ;
            PREFIX b: <http://ex/b/>
            INSERT DATA { b:s a:p "2" }
            """, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.AffectedCount);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/a/s> <http://ex/a/p> \"1\" }", TestContext.Current.CancellationToken).AskResult);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/b/s> <http://ex/a/p> \"2\" }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_SemicolonInsideLiteral_IsNotASeparator()
    {
        var result = SparqlEngine.Update(Store, "INSERT DATA { <http://ex/s> <http://ex/p> \"a ; b\" } ; INSERT DATA { <http://ex/s> <http://ex/q> \"c\" }", TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.AffectedCount);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/s> <http://ex/p> \"a ; b\" }", TestContext.Current.CancellationToken).AskResult);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/s> <http://ex/q> \"c\" }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_FailingMiddleOperation_AbortsTheRest()
    {
        // Spec: failure of an operation aborts the operations after it.
        // Operations before it have already taken effect (sequential, not all-or-nothing).
        var result = SparqlEngine.Update(Store, """
            INSERT DATA { <http://ex/first> <http://ex/p> "1" } ;
            LOAD <file:///nonexistent-adr046/missing.ttl> ;
            INSERT DATA { <http://ex/third> <http://ex/p> "3" }
            """, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("operation 2 of 3", result.ErrorMessage);
        Assert.Equal(1, result.AffectedCount);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/first> <http://ex/p> \"1\" }", TestContext.Current.CancellationToken).AskResult);
        Assert.False(SparqlEngine.Query(Store, "ASK { <http://ex/third> <http://ex/p> \"3\" }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_SilentFailingMiddleOperation_ContinuesWithTheRest()
    {
        var result = SparqlEngine.Update(Store, """
            INSERT DATA { <http://ex/first> <http://ex/p> "1" } ;
            LOAD SILENT <file:///nonexistent-adr046/missing.ttl> ;
            INSERT DATA { <http://ex/third> <http://ex/p> "3" }
            """, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.AffectedCount);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/first> <http://ex/p> \"1\" }", TestContext.Current.CancellationToken).AskResult);
        Assert.True(SparqlEngine.Query(Store, "ASK { <http://ex/third> <http://ex/p> \"3\" }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_SyntaxErrorInLaterOperation_ExecutesNothing()
    {
        // The whole request parses before anything executes.
        var result = SparqlEngine.Update(Store, "INSERT DATA { <http://ex/a> <http://ex/p> \"1\" } ; INSERT DATAA { <http://ex/b> <http://ex/p> \"2\" }", TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        Assert.False(SparqlEngine.Query(Store, "ASK { <http://ex/a> <http://ex/p> \"1\" }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_MissingSeparatorBetweenOperations_IsAParseError()
    {
        // Without ';' the second operation is not part of the grammar. It must be
        // rejected, never silently dropped.
        var result = SparqlEngine.Update(Store, "INSERT DATA { <http://ex/a> <http://ex/p> \"1\" } INSERT DATA { <http://ex/b> <http://ex/p> \"2\" }", TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        Assert.False(SparqlEngine.Query(Store, "ASK { <http://ex/a> <http://ex/p> \"1\" }", TestContext.Current.CancellationToken).AskResult);
        Assert.False(SparqlEngine.Query(Store, "ASK { <http://ex/b> <http://ex/p> \"2\" }", TestContext.Current.CancellationToken).AskResult);
    }

    [Fact]
    public void Update_EmptyRequest_SucceedsWithNothingAffected()
    {
        // [29] Update ::= Prologue ( Update1 ( ';' Update )? )? — a bare prologue is a valid request.
        var result = SparqlEngine.Update(Store, "PREFIX ex: <http://ex/>", TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(0, result.AffectedCount);
    }

    [Fact]
    public void Explain_WithoutStore_ReturnsText()
    {
        var plan = SparqlEngine.Explain("SELECT ?s ?p ?o WHERE { ?s ?p ?o }");

        Assert.NotNull(plan);
        Assert.Contains("QUERY PLAN", plan);
    }

    [Fact]
    public void Explain_WithStore_ReturnsAnalyzePlan()
    {
        PopulateTestData();

        var plan = SparqlEngine.Explain("SELECT ?s WHERE { ?s <http://ex/name> ?name }", Store);

        Assert.NotNull(plan);
        Assert.Contains("QUERY PLAN", plan);
    }

    [Fact]
    public void GetNamedGraphs_Empty_ReturnsEmpty()
    {
        var graphs = SparqlEngine.GetNamedGraphs(Store);
        Assert.NotNull(graphs);
        Assert.Empty(graphs);
    }

    [Fact]
    public void GetNamedGraphs_WithGraphs_ReturnsList()
    {
        Store.AddCurrent("<http://ex/s>", "<http://ex/p>", "\"o\"", "<http://ex/graph1>");
        Store.AddCurrent("<http://ex/s>", "<http://ex/p>", "\"o\"", "<http://ex/graph2>");

        var graphs = SparqlEngine.GetNamedGraphs(Store);

        Assert.NotNull(graphs);
        Assert.Equal(2, graphs.Count);
        Assert.Contains("<http://ex/graph1>", graphs);
        Assert.Contains("<http://ex/graph2>", graphs);
    }

    [Fact]
    public void GetStatistics_ReturnsStats()
    {
        PopulateTestData();

        var stats = SparqlEngine.GetStatistics(Store);

        Assert.True(stats.QuadCount >= 5);
        Assert.True(stats.AtomCount > 0);
        Assert.True(stats.TotalBytes > 0);
    }

    [Fact]
    public void Query_SelectWithAggregates_Works()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "SELECT (COUNT(?s) AS ?count) WHERE { ?s <http://ex/name> ?name }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(ExecutionResultKind.Select, result.Kind);
        Assert.NotNull(result.Rows);
        Assert.Single(result.Rows);
    }

    // Regression: `SELECT (COUNT(*) AS ?n) WHERE { ?s ?p ?o }` used to produce an
    // empty Variables array because ExecuteSelect built projectedNames from
    // ProjectedVariableCount only, ignoring aggregate aliases. Result rendered as
    // "(no variables selected)" even though the executor computed the right count.
    // Discovered verifying a 10M bulk-load via :count in the REPL.
    [Fact]
    public void Query_SelectAggregateOnly_ExposesAliasInVariables()
    {
        PopulateTestData();

        var result = SparqlEngine.Query(Store, "SELECT (COUNT(*) AS ?n) WHERE { ?s ?p ?o }", TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.NotNull(result.Variables);
        Assert.Contains("n", result.Variables);
        Assert.NotNull(result.Rows);
        Assert.Single(result.Rows);
        Assert.True(result.Rows[0].ContainsKey("n"),
            "Count result should be keyed by the aggregate alias 'n'");
    }

    #region Regression: escaped quote in stored literal (1.7.72)

    // Regression for commit 0a2f8f9 (fix(filter): GetLexicalForm / GetLangTagOrDatatype
    // skip escaped quotes). Pre-fix, Value.GetLexicalForm() used IndexOf('"') which
    // stopped at the first escaped \" inside the literal, truncating the lexical form.
    // Any substring after the first \" was unreachable via CONTAINS / STRSTARTS /
    // STRENDS / REGEX / UCASE / LCASE.
    //
    // Surfaced during dogfood — the recall-discipline rule's rdfs:comment contained
    // \"term\" and was unfindable via FILTER(CONTAINS(?c, "trigram")). W3C SPARQL 1.1
    // Query conformance (421/421) does not exercise CONTAINS against literals with
    // escape sequences; this regression set closes that coverage gap.

    [Fact]
    public void Update_InsertLiteralWithEscapedQuote_FilterContainsAfterEscape_Finds()
    {
        var update = "INSERT DATA { <http://ex/s> <http://ex/p> " +
                     "\"prefix \\\"escaped\\\" after-needle\" }";
        var insert = SparqlEngine.Update(Store, update, TestContext.Current.CancellationToken);
        Assert.True(insert.Success, insert.ErrorMessage);

        var query = SparqlEngine.Query(Store, "SELECT ?c WHERE { <http://ex/s> <http://ex/p> ?c " +
            "FILTER(CONTAINS(STR(?c), \"after-needle\")) }", TestContext.Current.CancellationToken);

        Assert.True(query.Success, query.ErrorMessage);
        Assert.NotNull(query.Rows);
        Assert.Single(query.Rows);
    }

    [Fact]
    public void Update_InsertLiteralWithEscapedQuote_FilterContainsWithoutStr_Finds()
    {
        var update = "INSERT DATA { <http://ex/s2> <http://ex/p> " +
                     "\"head \\\"mid\\\" tail-needle\" }";
        var insert = SparqlEngine.Update(Store, update, TestContext.Current.CancellationToken);
        Assert.True(insert.Success, insert.ErrorMessage);

        var query = SparqlEngine.Query(Store, "SELECT ?c WHERE { <http://ex/s2> <http://ex/p> ?c " +
            "FILTER(CONTAINS(?c, \"tail-needle\")) }", TestContext.Current.CancellationToken);

        Assert.True(query.Success, query.ErrorMessage);
        Assert.NotNull(query.Rows);
        Assert.Single(query.Rows);
    }

    [Fact]
    public void Update_InsertLiteralWithEscapedQuote_InGraph_FilterContainsInGraph_Finds()
    {
        var update = "INSERT DATA { GRAPH <http://ex/g> { " +
                     "<http://ex/s> <http://ex/p> \"prefix \\\"escaped\\\" after-needle\" } }";
        var insert = SparqlEngine.Update(Store, update, TestContext.Current.CancellationToken);
        Assert.True(insert.Success, insert.ErrorMessage);

        var query = SparqlEngine.Query(Store, "SELECT ?c WHERE { GRAPH <http://ex/g> { <http://ex/s> <http://ex/p> ?c " +
            "FILTER(CONTAINS(STR(?c), \"after-needle\")) } }", TestContext.Current.CancellationToken);

        Assert.True(query.Success, query.ErrorMessage);
        Assert.NotNull(query.Rows);
        Assert.Single(query.Rows);
    }

    [Fact]
    public void Update_InsertLiteralWithEscapedQuote_FilterStrStartsStrEndsRegex_Works()
    {
        var update = "INSERT DATA { <http://ex/s3> <http://ex/p> " +
                     "\"head \\\"middle\\\" tail\" }";
        var insert = SparqlEngine.Update(Store, update, TestContext.Current.CancellationToken);
        Assert.True(insert.Success, insert.ErrorMessage);

        // STRENDS targets text after the escape — the failure path pre-fix.
        var endsQuery = SparqlEngine.Query(Store, "SELECT ?c WHERE { <http://ex/s3> <http://ex/p> ?c " +
            "FILTER(STRENDS(STR(?c), \"tail\")) }", TestContext.Current.CancellationToken);
        Assert.True(endsQuery.Success, endsQuery.ErrorMessage);
        Assert.Single(endsQuery.Rows!);

        // STRSTARTS targets text before any escape — already worked pre-fix but
        // we pin it here so a future GetLexicalForm regression in either direction trips.
        var startsQuery = SparqlEngine.Query(Store, "SELECT ?c WHERE { <http://ex/s3> <http://ex/p> ?c " +
            "FILTER(STRSTARTS(STR(?c), \"head\")) }", TestContext.Current.CancellationToken);
        Assert.True(startsQuery.Success, startsQuery.ErrorMessage);
        Assert.Single(startsQuery.Rows!);

        // REGEX hits the same GetLexicalForm path.
        var regexQuery = SparqlEngine.Query(Store, "SELECT ?c WHERE { <http://ex/s3> <http://ex/p> ?c " +
            "FILTER(REGEX(STR(?c), \"tail$\")) }", TestContext.Current.CancellationToken);
        Assert.True(regexQuery.Success, regexQuery.ErrorMessage);
        Assert.Single(regexQuery.Rows!);
    }

    #endregion
}
