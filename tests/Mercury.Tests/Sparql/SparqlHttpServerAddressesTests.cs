// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Runtime.IO;
using SkyOmega.Mercury.Sparql.Protocol;
using SkyOmega.Mercury.Storage;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Sparql;

/// <summary>
/// A SPARQL endpoint on several addresses (ADR-065 D4): one port, every address answered; the service description
/// names the address a request reached; a start fails whole, never on some of the addresses.
/// </summary>
/// <remarks>
/// The two addresses every machine has are <c>localhost</c> and <c>127.0.0.1</c>. A request names its address in its
/// Host, and the endpoint answers only the names it listens on (ADR-070 D6), so the two are two addresses to it
/// although they reach the same interface. The port is the system's choice, one for both (port 0).
/// </remarks>
public sealed class SparqlHttpServerAddressesTests : IDisposable
{
    private readonly TempPath _dir;
    private readonly QuadStore _store;

    public SparqlHttpServerAddressesTests()
    {
        _dir = TempPath.Test("http-addresses");
        _dir.MarkOwnership();
        _store = new QuadStore(_dir.FullPath, null, null, StorageOptions.ForTesting);
        _store.AddCurrent("<urn:s>", "<urn:p>", "\"answered\"");
    }

    public void Dispose()
    {
        _store.Dispose();
        _dir.Cleanup();
    }

    private static readonly string[] BothAddresses = ["http://localhost:0/", "http://127.0.0.1:0/"];

    [Fact]
    public async Task OneServer_AnswersOnEveryAddress()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new SparqlHttpServer(() => _store, BothAddresses);
        server.Start();
        try
        {
            using var http = new HttpClient();
            var query = Uri.EscapeDataString("SELECT ?o WHERE { <urn:s> <urn:p> ?o }");
            Assert.Equal(new Uri(server.BaseUris[0]).Port, new Uri(server.BaseUris[1]).Port);
            foreach (var address in server.BaseUris)
            {
                var response = await http.GetAsync($"{address}sparql?query={query}", ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("answered", await response.Content.ReadAsStringAsync(ct));
            }
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task TheServiceDescription_NamesTheEndpointTheRequestReached()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new SparqlHttpServer(() => _store, BothAddresses);
        server.Start();
        try
        {
            using var http = new HttpClient();
            foreach (var address in server.BaseUris)
            {
                var description = await http.GetStringAsync($"{address}sparql", ct);
                Assert.Contains($"<{address}sparql> a sd:Service", description);
            }
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task AnAddressGivenTwice_IsListenedOnOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new SparqlHttpServer(() => _store, ["http://localhost:0/", "http://localhost:0"]);
        server.Start();

        var address = Assert.Single(server.BaseUris);
        try
        {
            using var http = new HttpClient();
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"{address}sparql", ct)).StatusCode);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public void NoAddress_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => new SparqlHttpServer(() => _store, Array.Empty<string>()));
    }

    [Fact]
    public async Task AnAddressThatCannotBeListenedOn_FailsTheStart_AndNoAddressIsLeftListening()
    {
        // 192.0.2.1 is TEST-NET-1 (RFC 5737), no machine's own address. The port is the system's choice, so no other
        // holds it: localhost is bound on it, and then the start fails on the address that is not the machine's.
        var server = new SparqlHttpServer(() => _store, ["http://localhost:0/", "http://192.0.2.1:0/"]);

        var refused = Assert.Throws<IOException>(server.Start);

        Assert.Equal("The address 192.0.2.1 is not this machine's.", refused.Message);
        Assert.False(server.IsListening);
        Assert.Equal(["http://localhost:0/", "http://192.0.2.1:0/"], server.BaseUris);
        // A server whose start failed is stopped and disposed without a further exception, so the start's is the one
        // its process reports.
        await server.StopAsync();
        server.Dispose();
    }

    [Fact]
    public async Task ARequestUnderAnotherName_IsRefused_UnlessTheEndpointHasTheName()
    {
        // What stands in front of an endpoint passes the Host on as its client wrote it (ADR-070 D6)
        var ct = TestContext.Current.CancellationToken;
        using var plain = new SparqlHttpServer(() => _store, "http://localhost:0/");
        using var named = new SparqlHttpServer(() => _store, "http://localhost:0/",
            new SparqlHttpServerOptions { Names = ["demo.example.org"] });
        plain.Start();
        named.Start();
        try
        {
            using var http = new HttpClient();
            using var toPlain = new HttpRequestMessage(HttpMethod.Get, $"{plain.BaseUris[0]}sparql");
            toPlain.Headers.Host = "demo.example.org";
            using var toNamed = new HttpRequestMessage(HttpMethod.Get, $"{named.BaseUris[0]}sparql");
            toNamed.Headers.Host = "demo.example.org";

            using var refused = await http.SendAsync(toPlain, ct);
            using var answered = await http.SendAsync(toNamed, ct);

            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("This endpoint is not demo.example.org", await refused.Content.ReadAsStringAsync(ct));
            Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
            Assert.Contains("<http://demo.example.org/sparql> a sd:Service", await answered.Content.ReadAsStringAsync(ct));
        }
        finally
        {
            await plain.StopAsync();
            await named.StopAsync();
        }
    }

    [Fact]
    public async Task ARequestThatWhatStandsInFrontDidNotPassOn_IsRefused_ThePageToo()
    {
        // A web server that starts the endpoint's process adds something of its own to every request it passes on,
        // as IIS's module for ASP.NET Core adds its token. A request without it came to the port past the web server,
        // and past its login. Here what stands in front adds the header From-The-Front with the value "yes".
        var ct = TestContext.Current.CancellationToken;
        using var server = new SparqlHttpServer(() => _store, "http://localhost:0/",
            new SparqlHttpServerOptions { PassedOn = header => header("From-The-Front") == "yes" });
        server.Start();
        try
        {
            using var http = new HttpClient();
            var query = $"{server.BaseUris[0]}sparql?query={Uri.EscapeDataString("SELECT ?o WHERE { <urn:s> <urn:p> ?o }")}";
            using var passedOn = new HttpRequestMessage(HttpMethod.Get, query);
            passedOn.Headers.Add("From-The-Front", "yes");
            using var withAnotherValue = new HttpRequestMessage(HttpMethod.Get, query);
            withAnotherValue.Headers.Add("From-The-Front", "no");

            using var answered = await http.SendAsync(passedOn, ct);
            using var refused = await http.SendAsync(withAnotherValue, ct);
            using var refusedWithout = await http.GetAsync(query, ct);
            using var refusedPage = await http.GetAsync(server.BaseUris[0], ct);

            Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
            Assert.Contains("answered", await answered.Content.ReadAsStringAsync(ct));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, refusedWithout.StatusCode);
            Assert.Contains("This endpoint answers only what the web server in front of it passes on",
                await refusedWithout.Content.ReadAsStringAsync(ct));
            Assert.Equal(HttpStatusCode.Forbidden, refusedPage.StatusCode);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Theory]
    [InlineData("localhost", "http://localhost:3032/")]
    [InlineData("100.67.254.98", "http://100.67.254.98:3032/")]
    [InlineData("elite.tail7f8646.ts.net", "http://elite.tail7f8646.ts.net:3032/")]
    [InlineData("+", "http://+:3032/")]
    [InlineData("::1", "http://[::1]:3032/")]
    [InlineData("[::1]", "http://[::1]:3032/")]
    [InlineData("fd7a:115c:a1e0::1", "http://[fd7a:115c:a1e0::1]:3032/")]
    public void TheAddressOfAHostAndAPort(string host, string address)
    {
        Assert.Equal(address, MercuryPorts.GetBaseUrl(host, 3032));
        Assert.Equal(address + "sparql", MercuryPorts.GetEndpoint(host, 3032));
    }

    [Fact]
    public void TheAddressOfAPortAlone_IsLocalhost()
    {
        Assert.Equal("http://localhost:3031/", MercuryPorts.GetBaseUrl(3031));
        Assert.Equal("http://localhost:3031/sparql", MercuryPorts.GetEndpoint(3031));
    }
}
