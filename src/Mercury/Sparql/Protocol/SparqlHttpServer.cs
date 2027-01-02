// SparqlHttpServer.cs
// SPARQL Protocol HTTP server implementation
// Based on W3C SPARQL 1.1 Protocol
// https://www.w3.org/TR/sparql11-protocol/
// No external dependencies, only BCL
// .NET 10 / C# 14

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Canyala.Mercury.Sparql.Results;
using Canyala.Mercury.Abstractions;
using Canyala.Mercury.Http;
using Canyala.Mercury.Rdf;
using Canyala.Mercury.Storage;

namespace Canyala.Mercury.Sparql.Protocol;

/// <summary>
/// SPARQL Protocol HTTP server, on Mercury's own HTTP server (<see cref="HttpServer"/>, ADR-070).
/// Implements W3C SPARQL 1.1 Protocol for query and update operations.
/// </summary>
/// <remarks>
/// Endpoints:
/// - GET/POST /sparql?query=... - Execute SPARQL query
/// - POST /sparql/update - Execute SPARQL Update
/// - GET /sparql - Service description (if no query parameter)
/// - GET / - Mercury's own page: the store's status, and a place to ask it
/// - GET /status - What the page shows of the store, as JSON
///
/// Content negotiation:
/// - Accept header determines result format (JSON, XML, CSV, TSV)
/// - Default format is JSON (application/sparql-results+json)
///
/// Web pages: a browser sends what any page asks it to, to any address it reaches, localhost included. A request that a
/// page of another site made is refused with 403, unless <see cref="SparqlHttpServerOptions.EnableCors"/> lets that site in.
/// </remarks>
public sealed class SparqlHttpServer : IDisposable, IAsyncDisposable
{
    private readonly HttpServer _server;
    private readonly Func<QuadStore> _storeFactory;
    private readonly SparqlHttpServerOptions _options;
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;

    /// <summary>
    /// The files of Mercury's own page, by the last part of the address that asks for each. They hold nothing of the
    /// store.
    /// </summary>
    private static readonly Dictionary<string, (string ContentType, byte[] Body)> PageFiles = new()
    {
        [""] = ("text/html; charset=utf-8", PageFile("index.html")),
        ["page.css"] = ("text/css; charset=utf-8", PageFile("page.css")),
        ["page.js"] = ("text/javascript; charset=utf-8", PageFile("page.js")),
        ["edgar.svg"] = ("image/svg+xml", PageFile("edgar.svg")),
        ["favicon.svg"] = ("image/svg+xml", PageFile("favicon.svg")),
    };

    private static byte[] PageFile(string name)
    {
        using var file = typeof(SparqlHttpServer).Assembly.GetManifestResourceStream("Canyala.Mercury.Page." + name)!;
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>
    /// Creates a new SPARQL HTTP server with a store factory.
    /// Each request resolves the store via the factory, enabling seamless store switching
    /// (e.g., after pruning) without restarting the server.
    /// </summary>
    /// <param name="storeFactory">Factory function that returns the current QuadStore.</param>
    /// <param name="baseUri">Base URI to listen on (e.g., "http://localhost:8080/").</param>
    /// <param name="options">Server configuration options.</param>
    public SparqlHttpServer(Func<QuadStore> storeFactory, string baseUri, SparqlHttpServerOptions? options = null)
        : this(storeFactory, [baseUri], options)
    {
    }

    /// <summary>
    /// Creates a new SPARQL HTTP server with a store factory, on several addresses, with every address answered
    /// (ADR-065 D4).
    /// </summary>
    /// <param name="storeFactory">Factory function that returns the current QuadStore.</param>
    /// <param name="baseUris">Base URIs to listen on, at least one (e.g., "http://localhost:3032/",
    /// "http://192.0.2.1:3032/"). A URI given twice is listened on once. Port 0 is a port the system chooses at the
    /// start; <see cref="BaseUris"/> then says which. With <see cref="SparqlHttpServerOptions.Certificate"/> every
    /// URI is <c>https://</c>, and without it none is.</param>
    /// <param name="options">Server configuration options.</param>
    public SparqlHttpServer(Func<QuadStore> storeFactory, IEnumerable<string> baseUris, SparqlHttpServerOptions? options = null)
    {
        _storeFactory = storeFactory ?? throw new ArgumentNullException(nameof(storeFactory));
        _options = options ?? new SparqlHttpServerOptions();
        _server = new HttpServer(baseUris, RespondAsync, _options.Names, certificate: _options.Certificate);
    }

    /// <summary>
    /// Creates a new SPARQL HTTP server with a fixed store.
    /// </summary>
    /// <param name="store">The QuadStore to query and update.</param>
    /// <param name="baseUri">Base URI to listen on (e.g., "http://localhost:8080/").</param>
    /// <param name="options">Server configuration options.</param>
    public SparqlHttpServer(QuadStore store, string baseUri, SparqlHttpServerOptions? options = null)
        : this(store is null ? throw new ArgumentNullException(nameof(store)) : () => store, [baseUri], options)
    {
    }

    /// <summary>
    /// Start the HTTP server and begin accepting requests.
    /// </summary>
    /// <exception cref="IOException">The server cannot listen on one of its addresses: "The port is in use." when it
    /// is, and otherwise what is wrong with the address. None is left listening.</exception>
    public void Start() => _server.Start();

    /// <summary>
    /// Stop the HTTP server gracefully: it stops taking connections, and returns once the responses in progress are
    /// written and its connections are closed, so the store can be closed after it (ADR-065 D3). A request that comes
    /// on a kept connection meanwhile is answered 503.
    /// </summary>
    public Task StopAsync() => _server.StopAsync();

    /// <summary>
    /// Whether the server is currently running.
    /// </summary>
    public bool IsListening => _server.IsListening;

    /// <summary>
    /// The base URIs the server listens on, each with its trailing slash. Once the server has started, a URI given
    /// with port 0 has the port the system chose.
    /// </summary>
    public IReadOnlyList<string> BaseUris => _server.BaseUris;

    /// <summary>
    /// One request: the query endpoint, the update endpoint, or 404. It returns the response's body, which the HTTP
    /// server writes; the HTTP server answers an exception with 500.
    /// </summary>
    private async Task<byte[]> RespondAsync(HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        // A request that did not come through what stands in front is refused before anything else, the page's files
        // too: whoever sent it reached this address past the web server and its login.
        if (_options.PassedOn is { } passedOn && !passedOn(name => request.Headers[name]))
            return response.Error(403, "Forbidden",
                "This endpoint answers only what the web server in front of it passes on");

        var path = request.Url.AbsolutePath;

        // The page's own files hold nothing of the store, so whoever asks gets them, a link on another site too. The
        // page may load only what this address serves and ask only this address, and no other page may frame it.
        if (request.HttpMethod is "GET" or "HEAD" && PageFiles.TryGetValue(path[(path.LastIndexOf('/') + 1)..], out var file))
        {
            response.ContentType = file.ContentType;
            response.Headers.Add("Content-Security-Policy", "default-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'");
            response.Headers.Add("X-Content-Type-Options", "nosniff");
            response.Headers.Add("Referrer-Policy", "no-referrer");
            response.Headers.Add("Cache-Control", "no-cache");
            return file.Body;
        }

        if (IsFromAnotherSite(request) && !LetsIn(request.Headers["Origin"]))
            return response.Error(403, "Forbidden",
                "This endpoint does not answer web pages of other sites");

        // Add CORS headers if enabled
        if (_options.EnableCors)
        {
            response.Headers.Add("Access-Control-Allow-Origin", _options.CorsOrigin);
            response.Headers.Add("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            response.Headers.Add("Access-Control-Allow-Headers", "Content-Type, Accept");
        }

        // Handle preflight
        if (request.HttpMethod == "OPTIONS")
        {
            response.StatusCode = 204;
            return [];
        }

        if (path.EndsWith("/status", StringComparison.OrdinalIgnoreCase))
            return Status(response);
        if (path.EndsWith("/sparql/update", StringComparison.OrdinalIgnoreCase))
            return await HandleUpdateRequestAsync(request, response, ct).ConfigureAwait(false);
        if (path.EndsWith("/sparql", StringComparison.OrdinalIgnoreCase))
            return await HandleQueryRequestAsync(request, response, ct).ConfigureAwait(false);
        return response.Error(404, "Not Found", "Unknown endpoint");
    }

    /// <summary>
    /// What Mercury's page shows of the store: what the REPL's <c>:stats</c> and <c>:graphs</c> say, and what serves it.
    /// </summary>
    private byte[] Status(HttpResponse response)
    {
        var store = _storeFactory();
        var statistics = SparqlEngine.GetStatistics(store);
        var graphs = statistics.NamedGraphs;

        using var body = new MemoryStream();
        using (var json = new Utf8JsonWriter(body))
        {
            json.WriteStartObject();
            json.WriteString("server", _options.Server ?? "Mercury");
            json.WriteString("runtime", RuntimeInformation.FrameworkDescription);
            json.WriteString("started", _started);
            json.WriteString("store", _options.StoreName ?? "");
            json.WriteString("profile", statistics.Profile.ToString());
            json.WriteBoolean("updates", _options.EnableUpdates);
            json.WriteNumber("quads", statistics.QuadCount);
            json.WriteNumber("held", statistics.HeldCount);
            json.WriteNumber("atoms", statistics.AtomCount);
            json.WriteNumber("bytes", statistics.TotalBytes);
            json.WriteStartObject("log");
            json.WriteNumber("transaction", statistics.WalTxId);
            json.WriteNumber("checkpoint", statistics.WalCheckpoint);
            json.WriteNumber("bytes", statistics.WalSize);
            json.WriteEndObject();
            json.WriteNumber("graphCount", graphs.Count);
            json.WriteStartArray("graphs");
            foreach (var graph in graphs.Order(StringComparer.Ordinal).Take(MostGraphsListed))
                json.WriteStringValue(graph.AsSpan().Trim("<>"));
            json.WriteEndArray();
            json.WriteEndObject();
        }
        response.ContentType = "application/json";
        response.Headers.Add("Cache-Control", "no-store");
        return body.ToArray();
    }

    private const int MostGraphsListed = 200;

    /// <summary>
    /// Whether a page of another site made the browser send the request. Sec-Fetch-Site says so, for a GET too: "none" is
    /// an address the user typed, "same-origin" a page of this address. A browser leaves it out when the endpoint is
    /// neither localhost nor HTTPS, and then a script's request and a form's still name their site in Origin. A program
    /// that is not a browser sends neither.
    /// </summary>
    /// <remarks>
    /// Reads are refused as updates are: a query can carry what it finds to any address with SERVICE, so a page takes it
    /// without reading the answer (measured 2026-12-28). A GET without either header, such as an image's from a page to an
    /// endpoint on a network's plain HTTP, cannot be told from a program's.
    /// </remarks>
    private static bool IsFromAnotherSite(HttpRequest request)
    {
        if (request.Headers["Sec-Fetch-Site"] is { } site)
            return site is not ("none" or "same-origin");
        return request.Headers["Origin"] is { } origin
            && !(Uri.TryCreate(origin, UriKind.Absolute, out var from) && from.Authority == request.Url.Authority);
    }

    private bool LetsIn(string? origin) => _options.EnableCors
        && (_options.CorsOrigin == "*" || string.Equals(_options.CorsOrigin, origin, StringComparison.OrdinalIgnoreCase));

    private async Task<byte[]> HandleQueryRequestAsync(HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        string? queryString = null;

        if (request.HttpMethod == "GET")
        {
            queryString = request.QueryParameter("query");
        }
        else if (request.HttpMethod == "POST")
        {
            var contentType = request.ContentType ?? "";

            if (contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
                var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                queryString = ParseFormParameter(body, "query");
            }
            else if (contentType.StartsWith("application/sparql-query", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
                queryString = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            else
            {
                return response.Error(415, "Unsupported Media Type",
                    "Expected application/x-www-form-urlencoded or application/sparql-query");
            }
        }
        else
        {
            return response.Error(405, "Method Not Allowed",
                "Query endpoint accepts GET or POST");
        }

        if (string.IsNullOrWhiteSpace(queryString))
        {
            return ServiceDescription(request, response);
        }

        // Determine output format from Accept header
        var acceptHeader = request.Headers["Accept"] ?? "";

        // Execute query via facade
        var store = _storeFactory();
        var result = SparqlEngine.Query(store, queryString);

        if (!result.Success)
        {
            return response.Error(400, "Bad Request",
                result.ErrorMessage ?? "Query execution failed");
        }

        // CONSTRUCT/DESCRIBE return RDF graphs, SELECT/ASK return SPARQL results
        if (result.Kind is ExecutionResultKind.Construct or ExecutionResultKind.Describe)
        {
            var rdfFormat = RdfFormatNegotiator.FromAcceptHeader(
                acceptHeader.AsSpan(),
                RdfFormat.Turtle);
            response.ContentType = RdfFormatNegotiator.GetContentType(rdfFormat);

            return FormatGraphResult(result, rdfFormat);
        }
        else if (result.Kind == ExecutionResultKind.Ask)
        {
            var format = string.IsNullOrEmpty(acceptHeader)
                ? SparqlResultFormat.Json
                : SparqlResultFormatNegotiator.FromAcceptHeader(acceptHeader.AsSpan(), SparqlResultFormat.Json);
            response.ContentType = SparqlResultFormatNegotiator.GetContentType(format);

            return FormatAskResult(result, format);
        }
        else
        {
            var format = string.IsNullOrEmpty(acceptHeader)
                ? SparqlResultFormat.Json
                : SparqlResultFormatNegotiator.FromAcceptHeader(acceptHeader.AsSpan(), SparqlResultFormat.Json);
            response.ContentType = SparqlResultFormatNegotiator.GetContentType(format);

            return FormatSelectResult(result, format);
        }
    }

    #region Result Formatting

    /// <summary>
    /// A SELECT result in <paramref name="format"/>, through the one writer of each SPARQL results format.
    /// </summary>
    private static byte[] FormatSelectResult(QueryResult result, SparqlResultFormat format)
    {
        using var memStream = new MemoryStream();
        using (var writer = new StreamWriter(memStream, leaveOpen: true))
        {
            var variables = result.Variables ?? [];
            var rows = result.Rows ?? [];

            switch (format)
            {
                case SparqlResultFormat.Xml:
                    using (var xml = new SparqlXmlResultWriter(writer))
                    {
                        xml.WriteHead(variables);
                        foreach (var row in rows)
                            xml.WriteResult(row);
                        xml.WriteEnd();
                    }
                    break;
                case SparqlResultFormat.Csv:
                case SparqlResultFormat.Tsv:
                    using (var delimited = new SparqlCsvResultWriter(writer, useTsv: format == SparqlResultFormat.Tsv))
                    {
                        delimited.WriteHead(variables);
                        foreach (var row in rows)
                            delimited.WriteResult(row);
                        delimited.WriteEnd();
                    }
                    break;
                default:
                    using (var json = new SparqlJsonResultWriter(writer))
                    {
                        json.WriteHead(variables);
                        foreach (var row in rows)
                            json.WriteResult(row);
                        json.WriteEnd();
                    }
                    break;
            }
        }
        return memStream.ToArray();
    }

    /// <summary>
    /// An ASK result: the JSON or XML results document, or for CSV and TSV, which define no boolean form, the word.
    /// </summary>
    private static byte[] FormatAskResult(QueryResult result, SparqlResultFormat format)
    {
        using var memStream = new MemoryStream();
        using (var writer = new StreamWriter(memStream, leaveOpen: true))
        {
            var answer = result.AskResult == true;
            switch (format)
            {
                case SparqlResultFormat.Json:
                    using (var json = new SparqlJsonResultWriter(writer))
                        json.WriteBooleanResult(answer);
                    break;
                case SparqlResultFormat.Xml:
                    using (var xml = new SparqlXmlResultWriter(writer))
                        xml.WriteBooleanResult(answer);
                    break;
                default:
                    writer.Write(answer ? "true" : "false");
                    break;
            }
        }
        return memStream.ToArray();
    }

    /// <summary>
    /// A CONSTRUCT or DESCRIBE result in the negotiated format, any of the six, its triples in the default graph. The
    /// format is the one the Content-Type names: N-Quads, TriG and JSON-LD used to get N-Triples under their own type.
    /// </summary>
    private static byte[] FormatGraphResult(QueryResult result, RdfFormat rdfFormat)
    {
        using var memStream = new MemoryStream();
        using (var writer = new StreamWriter(memStream, leaveOpen: true))
        using (var document = new RdfDocumentWriter(writer, rdfFormat))
        {
            foreach (var (s, p, o) in result.Triples ?? [])
                document.Write(s, p, o, ReadOnlySpan<char>.Empty);
        }
        return memStream.ToArray();
    }

    #endregion

    private async Task<byte[]> HandleUpdateRequestAsync(HttpRequest request, HttpResponse response, CancellationToken ct)
    {
        if (request.HttpMethod != "POST")
        {
            return response.Error(405, "Method Not Allowed",
                "Update endpoint accepts POST only");
        }

        if (!_options.EnableUpdates)
        {
            return response.Error(403, "Forbidden",
                "Updates are disabled on this endpoint");
        }

        string? updateString = null;
        var contentType = request.ContentType ?? "";

        if (contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
            var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            updateString = ParseFormParameter(body, "update");
        }
        else if (contentType.StartsWith("application/sparql-update", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
            updateString = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        else
        {
            return response.Error(415, "Unsupported Media Type",
                "Expected application/x-www-form-urlencoded or application/sparql-update");
        }

        if (string.IsNullOrWhiteSpace(updateString))
        {
            return response.Error(400, "Bad Request",
                "Missing update parameter");
        }

        var store = _storeFactory();
        var result = SparqlEngine.Update(store, updateString);

        if (result.Success)
        {
            response.StatusCode = 200;
            response.ContentType = "application/json";

            return Encoding.UTF8.GetBytes($"{{\"success\":true,\"affected\":{result.AffectedCount}}}");
        }
        return response.Error(400, "Bad Request", result.ErrorMessage ?? "Update failed");
    }

    private byte[] ServiceDescription(HttpRequest request, HttpResponse response)
    {
        response.ContentType = "text/turtle";
        response.StatusCode = 200;

        // The endpoint is the one the request reached: a server on several addresses has no one base URI, and a
        // listener's "+" or "*" is no IRI (ADR-065 D4).
        var baseUri = request.Url.GetLeftPart(UriPartial.Authority) + "/";

        var sb = new StringBuilder();
        sb.AppendLine("@prefix sd: <http://www.w3.org/ns/sparql-service-description#> .");
        sb.AppendLine("@prefix void: <http://rdfs.org/ns/void#> .");
        sb.AppendLine();
        sb.AppendLine($"<{baseUri}sparql> a sd:Service ;");
        sb.AppendLine("    sd:endpoint <sparql> ;");
        sb.AppendLine("    sd:supportedLanguage sd:SPARQL11Query ;");

        if (_options.EnableUpdates)
        {
            sb.AppendLine("    sd:supportedLanguage sd:SPARQL11Update ;");
        }

        // Supported SPARQL 1.1 features
        // See: https://www.w3.org/TR/sparql11-service-description/#sd-Feature
        sb.AppendLine("    sd:feature sd:DeresolvableURIs ;");
        sb.AppendLine("    sd:feature sd:UnionDefaultGraph ;");
        sb.AppendLine("    sd:feature sd:BasicFederatedQuery ;");

        // Extended features (custom extensions)
        // Property paths: ^, *, +, ?, /, |, !
        sb.AppendLine("    sd:extensionFunction <http://www.w3.org/ns/sparql-features#PropertyPaths> ;");
        // Subqueries: nested SELECT
        sb.AppendLine("    sd:extensionFunction <http://www.w3.org/ns/sparql-features#SubQueries> ;");
        // Aggregates: COUNT, SUM, AVG, MIN, MAX, GROUP_CONCAT, SAMPLE
        sb.AppendLine("    sd:extensionFunction <http://www.w3.org/ns/sparql-features#Aggregates> ;");
        // Negation: NOT EXISTS, MINUS
        sb.AppendLine("    sd:extensionFunction <http://www.w3.org/ns/sparql-features#Negation> ;");
        // Full-text search: text:match
        sb.AppendLine("    sd:extensionFunction <http://jena.apache.org/text#match> ;");

        // Result formats
        sb.AppendLine("    sd:resultFormat <http://www.w3.org/ns/formats/SPARQL_Results_JSON> ;");
        sb.AppendLine("    sd:resultFormat <http://www.w3.org/ns/formats/SPARQL_Results_XML> ;");
        sb.AppendLine("    sd:resultFormat <http://www.w3.org/ns/formats/SPARQL_Results_CSV> ;");
        sb.AppendLine("    sd:resultFormat <http://www.w3.org/ns/formats/SPARQL_Results_TSV> ;");

        // RDF output formats for CONSTRUCT/DESCRIBE
        sb.AppendLine("    sd:resultFormat <http://www.w3.org/ns/formats/Turtle> ;");
        sb.AppendLine("    sd:resultFormat <http://www.w3.org/ns/formats/N-Triples> ;");
        sb.AppendLine("    sd:resultFormat <http://www.w3.org/ns/formats/RDF_XML> .");

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static string? ParseFormParameter(string body, string name)
    {
        var pairs = body.Split('&');
        foreach (var pair in pairs)
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == name)
            {
                return WebUtility.UrlDecode(parts[1]);
            }
        }
        return null;
    }

    /// <summary>Stop the server and free what it holds. The store stays open.</summary>
    public void Dispose() => _server.Dispose();

    /// <summary>Stop the server and free what it holds. The store stays open.</summary>
    public ValueTask DisposeAsync() => _server.DisposeAsync();
}

/// <summary>
/// Configuration options for SparqlHttpServer.
/// </summary>
public sealed class SparqlHttpServerOptions
{
    /// <summary>
    /// Whether to enable SPARQL Update operations.
    /// Default: false (read-only).
    /// </summary>
    public bool EnableUpdates { get; set; } = false;

    /// <summary>
    /// Whether web pages of the site <see cref="CorsOrigin"/> names may use the endpoint (CORS). A page of any other site
    /// is refused, and with false every site's is.
    /// Default: false.
    /// </summary>
    public bool EnableCors { get; set; } = false;

    /// <summary>
    /// The site whose pages <see cref="EnableCors"/> lets in, as the browser names it ("https://app.example.org"), sent as
    /// Access-Control-Allow-Origin. "*" lets every site in: whoever browses from this machine then opens the store to
    /// every page they visit.
    /// Default: "*".
    /// </summary>
    public string CorsOrigin { get; set; } = "*";

    /// <summary>
    /// Names the endpoint answers to beside the hosts it listens on: the names of what stands in front of it, a site
    /// in a web server or a cluster's ingress, which pass a request's Host on as its client wrote it. A request whose
    /// Host is neither a host the endpoint listens on nor one of these is refused with 400 (ADR-070 D6).
    /// Default: none.
    /// </summary>
    public IReadOnlyList<string> Names { get; set; } = [];

    /// <summary>
    /// The certificate the endpoint serves HTTPS with, with its key and the authority's intermediate certificates
    /// (ADR-070 D9). With it the endpoint is HTTPS alone, on every address, and each base URI is <c>https://</c>.
    /// The encryption is .NET's and the system's. The endpoint serves TLS 1.2 and TLS 1.3 and no older version, and
    /// chooses no cipher.
    /// Default: null, and the endpoint is HTTP.
    /// </summary>
    public SslStreamCertificateContext? Certificate { get; set; }

    /// <summary>
    /// Whether what stands in front of the endpoint passed a request on, asked of every request before anything is
    /// answered, with the request's headers: the argument gives a header's value by its name, null when the request
    /// has none. A web server that started the endpoint's process adds something of its own to each request it passes
    /// on, as IIS's module for ASP.NET Core adds a token. False, and the request came past it: refused with 403.
    /// Default: null, and nothing stands in front that is asked.
    /// </summary>
    public Func<Func<string, string?>, bool>? PassedOn { get; set; }

    /// <summary>
    /// What serves the store, as the page says it: the tool and its version ("mercuryd 1.14.0").
    /// Default: null, and the page says "Mercury".
    /// </summary>
    public string? Server { get; set; }

    /// <summary>
    /// The store's name, as the page says it.
    /// Default: null, and the page names no store.
    /// </summary>
    public string? StoreName { get; set; }

    /// <summary>
    /// Maximum query execution time in milliseconds.
    /// Default: 30000 (30 seconds). Set to 0 for unlimited.
    /// </summary>
    public int QueryTimeoutMs { get; set; } = 30000;
}
