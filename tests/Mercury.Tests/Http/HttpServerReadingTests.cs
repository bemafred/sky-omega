// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using SkyOmega.Mercury.Http;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Http;

/// <summary>
/// How Mercury's HTTP server reads a request and writes its response (ADR-070 D2, D4): a request is read as RFC 9112
/// says, and one that it does not describe is refused with a status and words that say why, and its connection is
/// closed. Each test writes the bytes of its request itself.
/// </summary>
public sealed class HttpServerReadingTests
{
    /// <summary>
    /// The respond function of these tests: its response says what the server read, as the method, the address, the
    /// header X-Note and the body.
    /// </summary>
    private static async Task<byte[]> WhatWasRead(HttpRequest request, HttpResponse response, CancellationToken token)
    {
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
        var body = await reader.ReadToEndAsync(token);
        response.ContentType = "text/plain";
        return Encoding.UTF8.GetBytes($"{request.HttpMethod} {request.Url.AbsoluteUri} [{request.Headers["X-Note"]}] [{body}]");
    }

    [Fact]
    public async Task ARequest_IsRead_AsItsMethodItsAddressItsHeadersAndItsBody()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync(
            "POST /sparql?query=a%20b HTTP/1.1\r\nHost: localhost\r\nX-Note: one\r\nx-note:\ttwo \r\nContent-Length: 5\r\n\r\nhello", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(200, response.Status);
        Assert.Equal("OK", response.Reason);
        Assert.Equal("text/plain", response.Headers["Content-Type"]);
        Assert.Equal("POST http://localhost/sparql?query=a%20b [one, two] [hello]", response.Body);
        // The length is the body's, in bytes, and the response has the time it was made at
        Assert.Equal(Encoding.UTF8.GetByteCount(response.Body).ToString(), response.Headers["Content-Length"]);
        Assert.True(DateTimeOffset.TryParse(response.Headers["Date"], out _));
    }

    [Fact]
    public async Task TheConnectionIsKept_AndItsRequestsAreAnsweredInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // Two requests sent at once, and a third when they are answered
        await client.SendAsync(
            "POST /first HTTP/1.1\r\nHost: localhost\r\nContent-Length: 3\r\n\r\none"
            + "GET /second HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var first = await client.ReadResponseAsync(ct);
        var second = await client.ReadResponseAsync(ct);
        await client.SendAsync("GET /third HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var third = await client.ReadResponseAsync(ct);

        Assert.Equal("POST http://localhost/first [] [one]", first.Body);
        Assert.Equal("GET http://localhost/second [] []", second.Body);
        Assert.Equal("GET http://localhost/third [] []", third.Body);
        Assert.False(first.Headers.ContainsKey("Connection"));
    }

    [Fact]
    public async Task ARequestThatSaysClose_IsAnswered_AndItsConnectionIsClosedInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\nConnection: keep-alive, Close\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(200, response.Status);
        Assert.Equal("close", response.Headers["Connection"]);
        Assert.True(await client.ReadsTheEndAsync(ct));
    }

    [Fact]
    public async Task AChunkedBody_IsReadToItsEnd_AndNoFurther()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // Three chunks, the first with words after its size and the third's size in hex, then a trailer. The request
        // after it is read as a request, so the body ended where its last chunk said.
        await client.SendAsync(
            "POST /chunked HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: Chunked\r\n\r\n"
            + "5;note=x\r\nhello\r\n1\r\n \r\nA\r\n0123456789\r\n0\r\nX-Trailer: last\r\n\r\n"
            + "GET /next HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var chunked = await client.ReadResponseAsync(ct);
        var next = await client.ReadResponseAsync(ct);

        Assert.Equal("POST http://localhost/chunked [] [hello 0123456789]", chunked.Body);
        Assert.Equal("GET http://localhost/next [] []", next.Body);
    }

    [Fact]
    public async Task TheSameLengthSaidTwice_IsOneLength()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 5\r\nContent-Length: 5\r\n\r\nhello", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal("POST http://localhost/ [] [hello]", response.Body);
    }

    [Fact]
    public async Task EmptyLinesBeforeARequest_ArePassedOver()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("\r\n\r\nGET /after HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal("GET http://localhost/after [] []", response.Body);
    }

    [Fact]
    public async Task ATargetThatIsAnAddress_IsTheRequestsAddress_WhateverItsHostSays()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET http://localhost/there?x=1 HTTP/1.1\r\nHost: elsewhere.example\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal("GET http://localhost/there?x=1 [] []", response.Body);
    }

    [Theory]
    // The body's length: one way of saying it, and one length
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 5\r\nTransfer-Encoding: chunked\r\n\r\n", 400, "not both")]
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 5\r\nContent-Length: 6\r\n\r\n", 400, "one number of bytes")]
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: 5, 5\r\n\r\n", 400, "one number of bytes")]
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nContent-Length: +5\r\n\r\n", 400, "one number of bytes")]
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: gzip\r\n\r\n", 501, "chunked")]
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: gzip, chunked\r\n\r\n", 501, "chunked")]
    // A header: one line, and nothing between its name and its colon
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\nX-Note: a\r\n b\r\n\r\n", 400, "on one line")]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\nX-Note : a\r\n\r\n", 400, "no space before the colon")]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\nX-Note: a\nX-Other: b\r\n\r\n", 400, "no control character")]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\nX-Note: a\0b\r\n\r\n", 400, "no control character")]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\nno colon here\r\n\r\n", 400, "a name, a colon and a value")]
    // The Host: one
    [InlineData("GET / HTTP/1.1\r\nX-Note: a\r\n\r\n", 400, "one Host header")]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost\r\nHost: localhost\r\n\r\n", 400, "one Host header")]
    // The request line: a method, a target, and HTTP/1.1
    [InlineData("GET / HTTP/1.0\r\nHost: localhost\r\n\r\n", 505, "HTTP/1.0")]
    [InlineData("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n", 505, "HTTP/2.0")]
    [InlineData("HELLO\r\n\r\n", 400, "a method, a target and HTTP/1.1")]
    [InlineData("GET  / HTTP/1.1\r\nHost: localhost\r\n\r\n", 400, "one space between")]
    [InlineData("GET / http/1.1\r\nHost: localhost\r\n\r\n", 400, "a method, a target and HTTP/1.1")]
    [InlineData("GET sparql HTTP/1.1\r\nHost: localhost\r\n\r\n", 400, "begins with a slash")]
    [InlineData("OPTIONS * HTTP/1.1\r\nHost: localhost\r\n\r\n", 400, "begins with a slash")]
    [InlineData("GET /\u00e5 HTTP/1.1\r\nHost: localhost\r\n\r\n", 400, "percent-encoded")]
    // An expectation: 100-continue
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nExpect: a-miracle\r\nContent-Length: 5\r\n\r\n", 417, "a-miracle")]
    // A chunk: its size in hex on a line, its bytes, a line end
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\nfive\r\nhello\r\n0\r\n\r\n", 400, "its size in hex")]
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n5 \r\nhello\r\n0\r\n\r\n", 400, "its size in hex")]
    [InlineData("POST / HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n5\r\nhello!\r\n0\r\n\r\n", 400, "end with a line end")]
    public async Task ARequestThatRfc9112DoesNotDescribe_IsRefused_InWordsThatSayWhy_AndItsConnectionIsClosed(
        string request, int status, string words)
    {
        var ct = TestContext.Current.CancellationToken;
        var given = 0;
        await using var server = new HttpServer(["http://localhost:0/"], (read, response, token) =>
        {
            Interlocked.Increment(ref given);
            return WhatWasRead(read, response, token);
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync(request, ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(status, response.Status);
        Assert.Contains(words, response.Body);
        Assert.Equal("application/json", response.Headers["Content-Type"]);
        Assert.Equal("close", response.Headers["Connection"]);
        Assert.True(await client.ReadsTheEndAsync(ct));
        Assert.Equal(0, given);
    }

    [Fact]
    public async Task AnExpectationOf100Continue_IsMet_BeforeTheBodyIsRead()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // The client sends its body only when the server has said to go on
        await client.SendAsync("POST / HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 5\r\n\r\n", ct);
        var goOn = await client.ReadResponseAsync(ct);
        await client.SendAsync("hello", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(100, goOn.Status);
        Assert.Equal("Continue", goOn.Reason);
        Assert.Equal("POST http://localhost/ [] [hello]", response.Body);
    }

    [Fact]
    public async Task AHeadRequest_IsAnsweredWithItsBodysLength_AndNoBody()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], WhatWasRead);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        // A body after the head's response would be read as the start of the next response, which it is not
        await client.SendAsync("HEAD /head HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var head = await client.ReadResponseAsync(ct, toAHead: true);
        await client.SendAsync("GET /next HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var next = await client.ReadResponseAsync(ct);

        Assert.Equal(200, head.Status);
        Assert.Equal("HEAD http://localhost/head [] []".Length.ToString(), head.Headers["Content-Length"]);
        Assert.Equal(200, next.Status);
        Assert.Equal("GET http://localhost/next [] []", next.Body);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16 * 1024)]
    [InlineData(16 * 1024 + 1)]
    [InlineData(3 * 1024 * 1024 + 7)]
    public async Task AResponseOfAnySize_ArrivesWhole_AndTheNextOneAfterIt(int size)
    {
        // A small response is sent in one write and a large one in parts; either way its bytes are the body's, in
        // order, and the next response begins where it ends.
        var ct = TestContext.Current.CancellationToken;
        var body = new byte[size];
        for (var i = 0; i < size; i++)
            body[i] = (byte)('a' + i % 23);
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
            Task.FromResult(request.Url.AbsolutePath == "/body" ? body : "next"u8.ToArray()));
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET /body HTTP/1.1\r\nHost: localhost\r\n\r\nGET /next HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var first = await client.ReadResponseAsync(ct);
        var next = await client.ReadResponseAsync(ct);

        Assert.Equal($"{size}", first.Headers["Content-Length"]);
        Assert.True(Encoding.ASCII.GetString(body) == first.Body, "The body that arrived is not the one sent.");
        Assert.Equal("next", next.Body);
    }

    [Fact]
    public async Task A204_HasNoLengthAndNoBody()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
        {
            response.StatusCode = request.Url.AbsolutePath == "/nothing" ? 204 : 200;
            return Task.FromResult(Encoding.UTF8.GetBytes(request.Url.AbsolutePath));
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("OPTIONS /nothing HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var nothing = await client.ReadResponseAsync(ct);
        await client.SendAsync("GET /next HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var next = await client.ReadResponseAsync(ct);

        Assert.Equal(204, nothing.Status);
        Assert.Equal("No Content", nothing.Reason);
        Assert.False(nothing.Headers.ContainsKey("Content-Length"));
        Assert.Equal("/next", next.Body);
    }

    [Fact]
    public async Task AnExceptionOfTheRespondFunction_IsAnswered500_InItsWords_AndTheConnectionIsKept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
            request.Url.AbsolutePath == "/fails"
                ? throw new InvalidOperationException("The \"store\" is closed.")
                : WhatWasRead(request, response, token));
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET /fails HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var failed = await client.ReadResponseAsync(ct);
        await client.SendAsync("GET /next HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var next = await client.ReadResponseAsync(ct);

        Assert.Equal(500, failed.Status);
        Assert.Equal("{\"error\":\"Internal Server Error\",\"message\":\"The \\\"store\\\" is closed.\"}", failed.Body);
        Assert.Equal("GET http://localhost/next [] []", next.Body);
    }

    [Theory]
    [InlineData("Content-Length", "3")]
    [InlineData("Transfer-Encoding", "chunked")]
    [InlineData("Connection", "keep-alive")]
    public async Task AResponseThatSaysItsOwnLengthOrConnection_IsNotSent_AndItsRequestIsAnswered500(string name, string value)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
        {
            response.Headers.Add(name, value);
            return Task.FromResult("a longer body than three bytes"u8.ToArray());
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(500, response.Status);
        Assert.Contains("says its own length or connection", response.Body);
        Assert.Equal(Encoding.UTF8.GetByteCount(response.Body).ToString(), response.Headers["Content-Length"]);
    }

    [Fact]
    public async Task AResponseHeaderWithALineEnd_IsNotAdded_SoItBeginsNoOtherHeader()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
        {
            // What a client sent, put into a header as it is
            response.Headers.Add("X-Note", request.QueryParameter("note")!);
            return Task.FromResult("sent"u8.ToArray());
        });
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync("GET /?note=a%0D%0ASet-Cookie:+stolen HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(500, response.Status);
        Assert.False(response.Headers.ContainsKey("Set-Cookie"));
        Assert.False(response.Headers.ContainsKey("X-Note"));
    }

    [Theory]
    [InlineData("/?query=SELECT+%2A+WHERE+%7B+%3Fs+%3Fp+%22%C3%A5%22+%7D&other=1", "SELECT * WHERE { ?s ?p \"å\" }")]
    [InlineData("/?other=1&query=a%26b%3Dc", "a&b=c")]
    [InlineData("/?query=first&query=second", "first")]
    [InlineData("/?query", "")]
    [InlineData("/?other=1", null)]
    [InlineData("/", null)]
    public async Task AParameterOfTheQuery_IsDecoded(string target, string? query)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
            Task.FromResult(Encoding.UTF8.GetBytes(request.QueryParameter("query") ?? "(none)")));
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync($"GET {target} HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(query ?? "(none)", response.Body);
    }

    [Theory]
    [InlineData("text/plain", "utf-8")]
    [InlineData("text/plain; charset=iso-8859-1", "iso-8859-1")]
    [InlineData("text/plain; charset=\"ISO-8859-1\"", "iso-8859-1")]
    [InlineData("text/plain; charset=no-such-charset", "utf-8")]
    [InlineData("text/plain; charset=utf-7", "utf-8")]
    public async Task ABodysEncoding_IsTheOneItsContentTypeNames_AndUtf8WhenThatIsNoneItReads(string contentType, string encoding)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
            Task.FromResult(Encoding.UTF8.GetBytes(request.ContentEncoding.WebName)));
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync($"POST / HTTP/1.1\r\nHost: localhost\r\nContent-Type: {contentType}\r\nContent-Length: 0\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(200, response.Status);
        Assert.Equal(encoding, response.Body);
    }
}
