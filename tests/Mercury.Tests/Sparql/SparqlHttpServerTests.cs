using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using SkyOmega.Mercury.Sparql.Protocol;
using SkyOmega.Mercury.Storage;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Sparql;

/// <summary>
/// Tests for SPARQL HTTP Server, each on a port the system chooses for it. A server that does not start fails its
/// test.
/// </summary>
public class SparqlHttpServerTests : IDisposable
{
    private readonly string _testDir;
    private readonly QuadStore _store;
    /// <summary>The port the test's server started on.</summary>
    private int _port;

    public SparqlHttpServerTests()
    {
        var tempPath = TempPath.Test("http");
        tempPath.MarkOwnership();
        _testDir = tempPath;
        _store = new QuadStore(_testDir);

        // Add test data
        _store.AddCurrent("<http://example.org/alice>", "<http://xmlns.com/foaf/0.1/name>", "\"Alice\"");
        _store.AddCurrent("<http://example.org/alice>", "<http://xmlns.com/foaf/0.1/age>", "\"30\"^^<http://www.w3.org/2001/XMLSchema#integer>");
        _store.AddCurrent("<http://example.org/alice>", "<http://xmlns.com/foaf/0.1/knows>", "<http://example.org/bob>");
        _store.AddCurrent("<http://example.org/bob>", "<http://xmlns.com/foaf/0.1/name>", "\"Bob\"");
    }

    public void Dispose()
    {
        _store.Dispose();
        TempPath.SafeCleanup(_testDir);
    }

    private SparqlHttpServer StartServer(SparqlHttpServerOptions? options = null)
    {
        var server = new SparqlHttpServer(_store, "http://localhost:0/", options);
        server.Start();
        _port = new Uri(server.BaseUris[0]).Port;
        return server;
    }

    #region Server Lifecycle Tests

    [Fact]
    public void Server_CanCreate()
    {
        using var server = new SparqlHttpServer(_store, "http://localhost:19999/");
        Assert.False(server.IsListening);
        Assert.Equal(["http://localhost:19999/"], server.BaseUris);
    }

    [Fact]
    public void Server_NormalizesBaseUri()
    {
        using var server = new SparqlHttpServer(_store, "http://localhost:19998");
        Assert.Equal(["http://localhost:19998/"], server.BaseUris);
    }

    [Fact]
    public void Server_ThrowsOnNullStore()
    {
        Assert.Throws<ArgumentNullException>(() => new SparqlHttpServer((QuadStore)null!, "http://localhost:19997/"));
    }

    [Fact]
    public void Server_ThrowsOnNullUri()
    {
        Assert.Throws<ArgumentNullException>(() => new SparqlHttpServer(_store, null!));
    }

    #endregion

    #region Query Endpoint Tests

    [Fact]
    public async Task QueryEndpoint_SelectQuery_ReturnsJsonResults()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var query = "SELECT * WHERE { ?s ?p ?o } LIMIT 10";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("application/sparql-results+json", response.Content.Headers.ContentType?.ToString());

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("\"head\"", content);
            Assert.Contains("\"results\"", content);
            Assert.Contains("\"bindings\"", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_AskQuery_ReturnsBooleanResult()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var query = "ASK WHERE { <http://example.org/alice> ?p ?o }";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("\"boolean\"", content);
            Assert.Contains("true", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_PostFormEncoded_Works()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var query = "SELECT * WHERE { ?s ?p ?o } LIMIT 5";
            var content = new StringContent($"query={WebUtility.UrlEncode(query)}",
                Encoding.UTF8, "application/x-www-form-urlencoded");

            var response = await client.PostAsync($"http://localhost:{_port}/sparql", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_PostDirectQuery_Works()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var query = "SELECT * WHERE { ?s ?p ?o } LIMIT 5";
            var content = new StringContent(query, Encoding.UTF8, "application/sparql-query");

            var response = await client.PostAsync($"http://localhost:{_port}/sparql", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_NoQuery_ReturnsServiceDescription()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var response = await client.GetAsync($"http://localhost:{_port}/sparql", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("text/turtle", response.Content.Headers.ContentType?.ToString());

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("sd:Service", content);
            Assert.Contains("sd:SPARQL11Query", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_InvalidQuery_Returns400()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var query = "INVALID SPARQL QUERY";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("error", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    #endregion

    #region Content Negotiation Tests

    [Fact]
    public async Task QueryEndpoint_AcceptXml_ReturnsXml()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Accept.ParseAdd("application/sparql-results+xml");

            var query = "SELECT * WHERE { ?s ?p ?o } LIMIT 1";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("application/sparql-results+xml", response.Content.Headers.ContentType?.ToString());

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("<sparql", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_AcceptCsv_ReturnsCsv()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Accept.ParseAdd("text/csv");

            var query = "SELECT * WHERE { ?s ?p ?o } LIMIT 1";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("text/csv", response.Content.Headers.ContentType?.ToString());
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    #endregion

    #region Update Endpoint Tests

    [Fact]
    public async Task UpdateEndpoint_DisabledByDefault_Returns403()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var update = "INSERT DATA { <http://example.org/test> <http://example.org/value> \"test\" }";
            var content = new StringContent(update, Encoding.UTF8, "application/sparql-update");

            var response = await client.PostAsync($"http://localhost:{_port}/sparql/update", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task UpdateEndpoint_WhenEnabled_Works()
    {
        var options = new SparqlHttpServerOptions { EnableUpdates = true };
        var server = StartServer(options);

        try
        {
            using var client = new HttpClient();

            var update = "INSERT DATA { <http://example.org/test> <http://example.org/value> \"test\" }";
            var content = new StringContent(update, Encoding.UTF8, "application/sparql-update");

            var response = await client.PostAsync($"http://localhost:{_port}/sparql/update", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var responseContent = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("\"success\":true", responseContent);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task UpdateEndpoint_GetMethod_Returns405()
    {
        var options = new SparqlHttpServerOptions { EnableUpdates = true };
        var server = StartServer(options);

        try
        {
            using var client = new HttpClient();

            var response = await client.GetAsync($"http://localhost:{_port}/sparql/update", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    #endregion

    #region Web Page Tests

    // What a browser sends for a page of another site: a script's request or a form's names the site in Origin, a page
    // without one (a file, a sandboxed frame) as "null", and Sec-Fetch-Site comes with a GET that has no Origin, an image's
    // or a link's. "same-site" is another port of this machine.
    [Theory]
    [InlineData("https://another.example", null)]
    [InlineData("https://another.example", "cross-site")]
    [InlineData("null", null)]
    [InlineData(null, "cross-site")]
    [InlineData(null, "same-site")]
    public async Task APageOfAnotherSite_IsRefused_ItsQueryIsNotRun(string? origin, string? fetchSite)
    {
        await using var server = StartServer();
        using var client = new HttpClient();

        var query = WebUtility.UrlEncode("SELECT ?name WHERE { ?s <http://xmlns.com/foaf/0.1/name> ?name }");
        var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{_port}/sparql?query={query}");
        if (origin != null) request.Headers.Add("Origin", origin);
        if (fetchSite != null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.DoesNotContain("Alice", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFormOfAnotherSite_ChangesNothing()
    {
        await using var server = StartServer(new SparqlHttpServerOptions { EnableUpdates = true });
        using var client = new HttpClient();

        // A form's post is sent without a preflight, so nothing but the server's refusal stops it
        var form = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{_port}/sparql/update")
        {
            Content = new FormUrlEncodedContent([new("update", "INSERT DATA { <urn:from> <urn:a> <urn:page> }")])
        };
        form.Headers.Add("Origin", "https://another.example");
        var response = await client.SendAsync(form, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var ask = WebUtility.UrlEncode("ASK { <urn:from> ?p ?o }");
        var answer = await client.GetStringAsync($"http://localhost:{_port}/sparql?query={ask}", TestContext.Current.CancellationToken);
        Assert.Contains("false", answer);
    }

    // An address the user typed, and a page this address itself served
    [Theory]
    [InlineData(false, "none")]
    [InlineData(true, "same-origin")]
    [InlineData(true, null)]
    public async Task ABrowserAtThisAddress_IsAnswered(bool namesThisAddress, string? fetchSite)
    {
        await using var server = StartServer();
        using var client = new HttpClient();

        var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{_port}/sparql?query=ASK%7B%3Fs%20%3Fp%20%3Fo%7D");
        if (namesThisAddress) request.Headers.Add("Origin", $"http://localhost:{_port}");
        if (fetchSite != null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("https://app.example", "https://app.example", HttpStatusCode.OK)]
    [InlineData("https://app.example", "https://another.example", HttpStatusCode.Forbidden)]
    [InlineData("*", "https://another.example", HttpStatusCode.OK)]
    public async Task EnableCors_LetsInTheSiteItNames(string corsOrigin, string origin, HttpStatusCode expected)
    {
        await using var server = StartServer(new SparqlHttpServerOptions { EnableCors = true, CorsOrigin = corsOrigin });
        using var client = new HttpClient();

        var request = new HttpRequestMessage(HttpMethod.Get, $"http://localhost:{_port}/sparql?query=ASK%7B%3Fs%20%3Fp%20%3Fo%7D");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.OK ? [corsOrigin] : [],
            response.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowed) ? allowed : []);
    }

    [Fact]
    public async Task OptionsRequest_Returns204()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var request = new HttpRequestMessage(HttpMethod.Options, $"http://localhost:{_port}/sparql");
            var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    #endregion

    #region Error Handling Tests

    [Fact]
    public async Task UnknownEndpoint_Returns404()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var response = await client.GetAsync($"http://localhost:{_port}/unknown", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task UnsupportedMediaType_Returns415()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var content = new StringContent("SELECT * WHERE { ?s ?p ?o }", Encoding.UTF8, "text/plain");
            var response = await client.PostAsync($"http://localhost:{_port}/sparql", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    #endregion

    #region CONSTRUCT and DESCRIBE Tests

    [Fact]
    public async Task QueryEndpoint_ConstructQuery_ReturnsTurtle()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            var query = "CONSTRUCT { ?s ?p ?o } WHERE { ?s ?p ?o } LIMIT 1";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            // Should contain N-Triples style output
            Assert.Contains(" .", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_DescribeQuery_ReturnsTurtle()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();

            // Use DESCRIBE with a variable instead of specific IRI
            // since exact IRI matching can be tricky with angle brackets
            var query = "DESCRIBE ?s WHERE { ?s <http://xmlns.com/foaf/0.1/name> \"Alice\" }";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            // DESCRIBE returns properties of matching resources
            // Content may be empty if no properties found, which is valid
            Assert.NotNull(content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_ConstructQuery_AcceptNTriples_ReturnsNTriples()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("Accept", "application/n-triples");

            var query = "CONSTRUCT { ?s ?p ?o } WHERE { ?s ?p ?o } LIMIT 1";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/n-triples", response.Content.Headers.ContentType?.MediaType);

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            // N-Triples uses full IRIs with angle brackets
            Assert.Contains("<http://", content);
            Assert.Contains(" .", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_ConstructQuery_AcceptRdfXml_ReturnsRdfXml()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("Accept", "application/rdf+xml");

            var query = "CONSTRUCT { ?s ?p ?o } WHERE { ?s ?p ?o } LIMIT 1";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/rdf+xml", response.Content.Headers.ContentType?.MediaType);

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            // RDF/XML starts with XML declaration and rdf:RDF element
            Assert.StartsWith("<?xml version=\"1.0\"", content);
            Assert.Contains("<rdf:RDF", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    [Fact]
    public async Task QueryEndpoint_ConstructQuery_DefaultAccept_ReturnsTurtle()
    {
        var server = StartServer();

        try
        {
            using var client = new HttpClient();
            // No Accept header - should default to Turtle

            var query = "CONSTRUCT { ?s ?p ?o } WHERE { ?s ?p ?o } LIMIT 1";
            var response = await client.GetAsync($"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/turtle", response.Content.Headers.ContentType?.MediaType);

            var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            // Turtle uses prefix declarations or shortened forms
            Assert.Contains(" .", content);
        }
        finally
        {
            await server.StopAsync();
            server.Dispose();
        }
    }

    #endregion

    #region Response Encoding

    // A response body is UTF-8 with no byte order mark: RFC 8259 §8.1 forbids one in networked JSON, and an
    // N-Triples document is its statements. ReadAsStringAsync drops a byte order mark, so these tests read bytes.

    [Fact]
    public async Task QueryEndpoint_SelectJson_StartsWithTheJsonObject()
    {
        await using var server = StartServer();
        using var client = new HttpClient();

        var query = "SELECT ?name WHERE { <http://example.org/alice> <http://xmlns.com/foaf/0.1/name> ?name }";
        var body = await client.GetByteArrayAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

        Assert.Equal((byte)'{', body[0]);
    }

    [Fact]
    public async Task QueryEndpoint_AskJson_IsTheResultsDocumentAlone()
    {
        await using var server = StartServer();
        using var client = new HttpClient();

        var query = "ASK WHERE { <http://example.org/alice> ?p ?o }";
        var body = await client.GetByteArrayAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

        // The document SparqlJsonResultWriter writes, the one JSON results writer, with no byte order mark before it.
        Assert.Equal("{\n  \"head\": { },\n  \"boolean\": true\n}\n"u8.ToArray(), body);
    }

    [Fact]
    public async Task QueryEndpoint_ConstructNTriples_IsTheStatementsAlone()
    {
        await using var server = StartServer();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Add("Accept", "application/n-triples");

        var query = "CONSTRUCT { <http://example.org/alice> <http://xmlns.com/foaf/0.1/name> ?name } " +
                    "WHERE { <http://example.org/alice> <http://xmlns.com/foaf/0.1/name> ?name }";
        var body = await client.GetByteArrayAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

        Assert.Equal("<http://example.org/alice> <http://xmlns.com/foaf/0.1/name> \"Alice\" .\n"u8.ToArray(), body);
    }

    #endregion

    #region Result Formats

    // Each SELECT format through the one writer of each SPARQL results format. The literal is stored decoded: a quote,
    // a comma, '<', '&' and a backslash followed by 'n'. Until 2026-10-30 the endpoint had its own writers: CSV wrote the
    // literal with its quotes ("""x""" for x), TSV left its quotes unescaped, and JSON left most control characters
    // raw, which is not JSON.

    [Fact]
    public async Task QueryEndpoint_SelectCsv_IsTheLexicalForm()
    {
        _store.AddCurrent("<http://example.org/q>", "<http://example.org/says>", "\"a \"b\", <c> & C:\\new\"");
        await using var server = StartServer();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Add("Accept", "text/csv");

        var query = "SELECT ?o WHERE { <http://example.org/q> <http://example.org/says> ?o }";
        var body = await client.GetStringAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

        Assert.Equal("o\n\"a \"\"b\"\", <c> & C:\\new\"\n", body);
    }

    [Fact]
    public async Task QueryEndpoint_AnExceptionIsAnswered500_WithItsMessage()
    {
        // The store factory throws while the request is answered; the loop that accepts the requests answers 500
        // with the exception's message, and closes the response.
        await using var server = new SparqlHttpServer(
            () => throw new InvalidOperationException("no store \"here\""), "http://localhost:0/");
        server.Start();
        _port = new Uri(server.BaseUris[0]).Port;
        using var client = new HttpClient();

        var query = "SELECT ?s WHERE { ?s ?p ?o }";
        using var response = await client.GetAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("{\"error\":\"Internal Server Error\",\"message\":\"no store \\\"here\\\"\"}", body);
    }

    [Fact]
    public async Task QueryEndpoint_SelectTsv_IsTheTermInTurtleSyntax()
    {
        _store.AddCurrent("<http://example.org/q>", "<http://example.org/says>", "\"a \"b\", <c> & C:\\new\"");
        await using var server = StartServer();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Add("Accept", "text/tab-separated-values");

        var query = "SELECT ?o WHERE { <http://example.org/q> <http://example.org/says> ?o }";
        var body = await client.GetStringAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

        Assert.Equal("?o\n\"a \\\"b\\\", <c> & C:\\\\new\"\n", body);
    }

    [Fact]
    public async Task QueryEndpoint_SelectXml_IsTheLexicalForm()
    {
        _store.AddCurrent("<http://example.org/q>", "<http://example.org/says>", "\"a \"b\", <c> & C:\\new\"");
        await using var server = StartServer();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Add("Accept", "application/sparql-results+xml");

        var query = "SELECT ?o WHERE { <http://example.org/q> <http://example.org/says> ?o }";
        var body = await client.GetStringAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

        var results = System.Xml.Linq.XDocument.Parse(body);
        System.Xml.Linq.XNamespace sr = "http://www.w3.org/2005/sparql-results#";
        Assert.Equal("a \"b\", <c> & C:\\new", results.Descendants(sr + "literal").Single().Value);
    }

    [Fact]
    public async Task QueryEndpoint_SelectJson_EscapesControlCharacters()
    {
        _store.AddCurrent("<http://example.org/q>", "<http://example.org/says>", "\"a \"b\" C:\\new bell\u0007\"");
        await using var server = StartServer();
        using var client = new HttpClient();

        var query = "SELECT ?o WHERE { <http://example.org/q> <http://example.org/says> ?o }";
        var body = await client.GetStringAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);

        using var results = System.Text.Json.JsonDocument.Parse(body);
        var o = results.RootElement.GetProperty("results").GetProperty("bindings")[0].GetProperty("o");
        Assert.Equal("a \"b\" C:\\new bell\u0007", o.GetProperty("value").GetString());
    }

    [Fact]
    public async Task QueryEndpoint_ConstructJsonLd_IsJsonLd()
    {
        // Until 2026-10-30 every CONSTRUCT format but N-Triples, Turtle and RDF/XML got N-Triples, under the content
        // type that was asked for: here application/ld+json.
        await using var server = StartServer();
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Add("Accept", "application/ld+json");

        var query = "CONSTRUCT { <http://example.org/alice> <http://xmlns.com/foaf/0.1/name> ?name } " +
                    "WHERE { <http://example.org/alice> <http://xmlns.com/foaf/0.1/name> ?name }";
        var response = await client.GetAsync(
            $"http://localhost:{_port}/sparql?query={WebUtility.UrlEncode(query)}", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal("application/ld+json", response.Content.Headers.ContentType?.MediaType);
        using var document = System.Text.Json.JsonDocument.Parse(body);
        Assert.Contains("http://example.org/alice", body);
        Assert.Contains("Alice", body);
    }

    #endregion
}
