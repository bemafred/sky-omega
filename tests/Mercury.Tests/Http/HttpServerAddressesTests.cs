// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using SkyOmega.Mercury.Http;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Tests.Http;

/// <summary>
/// Where Mercury's HTTP server listens and which names it answers to (ADR-070 D6), and what a start that fails says
/// (D8). A host is bound at the start; a request is answered when its Host names a host the server listens on, or a
/// name given beside them, and is refused under any other name. On loopback, <c>localhost</c>, <c>127.0.0.1</c> and
/// <c>[::1]</c> are one name.
/// </summary>
public sealed class HttpServerAddressesTests
{
    private static Task<byte[]> TheHost(HttpRequest request, HttpResponse response, CancellationToken token) =>
        Task.FromResult(Encoding.UTF8.GetBytes(request.Url.Authority));

    [Fact]
    public async Task Localhost_IsBothLoopbackAddresses_OnOnePort()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://localhost:0/"], TheHost);
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;

        using var four = await WireClient.ConnectAsync(port, ct, IPAddress.Loopback);
        await four.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
        Assert.Equal("localhost", (await four.ReadResponseAsync(ct)).Body);

        // ::1 where the machine has it: a name's address that is not the machine's is passed by
        bool hasSix;
        using (var probe = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp))
        {
            try
            {
                probe.Bind(new IPEndPoint(IPAddress.IPv6Loopback, 0));
                hasSix = true;
            }
            catch (SocketException)
            {
                hasSix = false;
            }
        }
        if (hasSix)
        {
            using var six = await WireClient.ConnectAsync(port, ct, IPAddress.IPv6Loopback);
            await six.SendAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", ct);
            Assert.Equal("localhost", (await six.ReadResponseAsync(ct)).Body);
        }
    }

    [Fact]
    public async Task AnAddress_IsListenedOnAsItself_AndNoOther()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://127.0.0.1:0/"], TheHost);
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;

        using var four = await WireClient.ConnectAsync(port, ct, IPAddress.Loopback);
        await four.SendAsync($"GET / HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n", ct);
        Assert.Equal($"127.0.0.1:{port}", (await four.ReadResponseAsync(ct)).Body);

        if (Socket.OSSupportsIPv6)
            await Assert.ThrowsAnyAsync<SocketException>(() => WireClient.ConnectAsync(port, ct, IPAddress.IPv6Loopback));
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LocalHost:8080", true)]
    [InlineData("localhost:1", true)]
    [InlineData("demo.example.org", true)]
    [InlineData("Demo.Example.Org:443", true)]
    [InlineData("elsewhere.example", false)]
    [InlineData("192.0.2.7", false)]
    [InlineData("127.0.0.2", false)]
    [InlineData("[::2]", false)]
    [InlineData("localhost.", false)]
    [InlineData("localhost.elsewhere.example", false)]
    [InlineData("demo.example.org:x", false)]
    public async Task ARequest_IsAnswered_UnderTheNamesTheServerHas_AndRefusedUnderAnyOther(string host, bool answered)
    {
        var ct = TestContext.Current.CancellationToken;
        var given = 0;
        await using var server = new HttpServer(["http://localhost:0/"], (request, response, token) =>
        {
            Interlocked.Increment(ref given);
            return TheHost(request, response, token);
        }, names: ["demo.example.org"]);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0]).Port, ct);

        await client.SendAsync($"GET / HTTP/1.1\r\nHost: {host}\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        if (answered)
        {
            Assert.Equal(200, response.Status);
            Assert.Equal(host.ToLowerInvariant(), response.Body);
        }
        else
        {
            // A page of another site that points its own name at this machine gets this, and the store is not asked
            Assert.Equal(400, response.Status);
            Assert.Contains($"This endpoint is not {host}", response.Body);
            Assert.Equal(0, given);
            Assert.True(await client.ReadsTheEndAsync(ct));
        }
    }

    [Theory]
    [InlineData("localhost", "127.0.0.1")]
    [InlineData("localhost", "[::1]")]
    [InlineData("127.0.0.1", "localhost")]
    [InlineData("127.0.0.1", "[::1]")]
    [InlineData("[::1]", "localhost")]
    [InlineData("[::1]", "127.0.0.1")]
    public async Task OnLoopback_LocalhostAndBothLoopbackAddresses_AreOneName(string listensOn, string host)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer([$"http://{listensOn}:0/"], TheHost);
        try
        {
            server.Start();
        }
        catch (IOException) when (listensOn == "[::1]" && !Socket.OSSupportsIPv6)
        {
            // A machine without IPv6 has no ::1 to listen on
            return;
        }
        var port = new Uri(server.BaseUris[0]).Port;
        using var client = await WireClient.ConnectAsync(port, ct, listensOn == "[::1]" ? IPAddress.IPv6Loopback : IPAddress.Loopback);

        // With a port that is not the server's, as through a tunnel: the port is not compared
        await client.SendAsync($"GET / HTTP/1.1\r\nHost: {host}:1\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(200, response.Status);
        Assert.Equal($"{host}:1", response.Body);
    }

    [Fact]
    public async Task OffLoopback_ALoopbackName_IsRefused()
    {
        var ct = TestContext.Current.CancellationToken;
        // An address of the machine's that other machines reach it at; a machine with no network has none
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(card => card.OperationalStatus == OperationalStatus.Up && card.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(card => card.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(candidate));
        if (address is null)
            return;
        await using var server = new HttpServer([$"http://{address}:0/"], TheHost);
        server.Start();
        var port = new Uri(server.BaseUris[0]).Port;

        foreach (var host in new[] { "localhost", "127.0.0.1", "[::1]" })
        {
            using var client = await WireClient.ConnectAsync(port, ct, address);
            await client.SendAsync($"GET / HTTP/1.1\r\nHost: {host}\r\n\r\n", ct);
            var response = await client.ReadResponseAsync(ct);

            Assert.Equal(400, response.Status);
            Assert.Contains($"This endpoint is not {host}", response.Body);
        }
        using var itself = await WireClient.ConnectAsync(port, ct, address);
        await itself.SendAsync($"GET / HTTP/1.1\r\nHost: {address}\r\n\r\n", ct);
        Assert.Equal(200, (await itself.ReadResponseAsync(ct)).Status);
    }

    [Fact]
    public async Task UnderEveryAddress_AHostThatIsNoName_IsRefusedAsThat()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer(["http://+:0/"], TheHost);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0].Replace("+", "localhost")).Port, ct);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: a name with spaces\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal(400, response.Status);
        Assert.Contains("A request's Host is a name or an address", response.Body);
    }

    [Theory]
    [InlineData("+")]
    [InlineData("*")]
    public async Task UnderEveryAddress_EveryNameIsAnswered(string every)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer([$"http://{every}:0/"], TheHost);
        server.Start();
        using var client = await WireClient.ConnectAsync(new Uri(server.BaseUris[0].Replace(every, "localhost")).Port, ct);

        await client.SendAsync("GET / HTTP/1.1\r\nHost: any.name.example\r\n\r\n", ct);
        var response = await client.ReadResponseAsync(ct);

        Assert.Equal("any.name.example", response.Body);
    }

    [Fact]
    public async Task Port0_IsOnePortTheSystemChooses_AndTheAddressesSayWhichOnceTheServerHasStarted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var one = new HttpServer(["http://localhost:0", "http://127.0.0.1:0/"], TheHost);
        await using var other = new HttpServer(["http://LOCALHOST:0/", "http://localhost:0/"], TheHost);
        var before = one.BaseUris.ToArray();

        one.Start();
        other.Start();

        Assert.Equal(["http://localhost:0/", "http://127.0.0.1:0/"], before);
        // One port for the addresses of one server, another for the other's; an address given twice is one address
        var port = new Uri(one.BaseUris[0]).Port;
        Assert.NotEqual(0, port);
        Assert.Equal([$"http://localhost:{port}/", $"http://127.0.0.1:{port}/"], one.BaseUris);
        var others = new Uri(Assert.Single(other.BaseUris)).Port;
        Assert.NotEqual(0, others);
        Assert.NotEqual(port, others);
        Assert.True(one.IsListening);
        using var client = await WireClient.ConnectAsync(port, ct);
        await client.SendAsync("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n", ct);
        Assert.Equal(200, (await client.ReadResponseAsync(ct)).Status);
    }

    [Theory]
    [InlineData("localhost", "127.0.0.1")]
    [InlineData("127.0.0.1", "localhost")]
    [InlineData("localhost", "+")]
    [InlineData("127.0.0.1", "0.0.0.0")]
    [InlineData("0.0.0.0", "+")]
    public async Task AnAddressThatTwoHostsStandFor_IsListenedOnOnce_AndBothHostsAreAnswered(string first, string second)
    {
        // 127.0.0.1 is an address of both hosts: bound once for each, the second would find the port in use, and so
        // would every address after one of its addresses. The port is the system's choice, so no other holds it.
        var ct = TestContext.Current.CancellationToken;
        await using var server = new HttpServer([$"http://{first}:0/", $"http://{second}:0/"], TheHost);

        server.Start();

        var port = new Uri(server.BaseUris[0]).Port;
        Assert.Equal([$"http://{first}:{port}/", $"http://{second}:{port}/"], server.BaseUris);
        using var client = await WireClient.ConnectAsync(port, ct);
        foreach (var host in new[] { first, second })
        {
            if (host == "+")
                continue;
            await client.SendAsync($"GET / HTTP/1.1\r\nHost: {host}:{port}\r\n\r\n", ct);
            var response = await client.ReadResponseAsync(ct);
            Assert.Equal(200, response.Status);
            Assert.Equal($"{host}:{port}", response.Body);
        }
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("+")]
    public void AStart_OnAnAddressThatASocketHolds_SaysThePortIsInUse_InMercurysWords(string host)
    {
        // The holder holds what the host stands for: 127.0.0.1, or for + every address, of both families where the
        // machine has both.
        var held = host != "+" ? IPAddress.Loopback : Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any;
        using var holder = new Socket(held.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        if (held.Equals(IPAddress.IPv6Any))
            holder.DualMode = true;
        holder.Bind(new IPEndPoint(held, 0));
        holder.Listen();
        var port = ((IPEndPoint)holder.LocalEndPoint!).Port;
        using var server = new HttpServer([$"http://{host}:{port}/"], TheHost);

        var refused = Assert.Throws<IOException>(server.Start);

        Assert.Equal("The port is in use.", refused.Message);
        Assert.IsType<SocketException>(refused.InnerException);
        Assert.False(server.IsListening);
    }

    [Fact]
    public async Task AStart_OnEveryAddress_BesideASocketThatHoldsOneOfThem_IsRefusedOnLinuxAndWindows_AndOnMacOSBothListen()
    {
        // Whether every address and one address of a port are the same thing is the system's rule, and the server
        // says what the system says. Linux and Windows refuse the start. macOS lets both listen, and gives the one
        // address's connections to the socket that holds it (measured on macOS 26.4.1, 2026-12-28).
        var ct = TestContext.Current.CancellationToken;
        using var holder = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        holder.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        holder.Listen();
        var port = ((IPEndPoint)holder.LocalEndPoint!).Port;
        await using var server = new HttpServer([$"http://+:{port}/"], TheHost);

        if (!OperatingSystem.IsMacOS())
        {
            var refused = Assert.Throws<IOException>(server.Start);
            Assert.Equal("The port is in use.", refused.Message);
            Assert.False(server.IsListening);
            return;
        }

        server.Start();
        Assert.True(server.IsListening);
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), ct);
        using var theHolders = await holder.AcceptAsync(ct).AsTask().WaitAsync(WireClient.Patience, ct);
        Assert.Equal(client.LocalEndPoint, theHolders.RemoteEndPoint);
    }

    [Fact]
    public void AStartThatFailsOnOneAddress_FailsWhole_AndLeavesNoAddressBound()
    {
        // The first address is the machine's and the second is not (192.0.2.1 is an address for documentation). The
        // port is one the system named free a moment ago, and another can take it at any time: before the start,
        // which then says the port is in use, or after it, when the test binds the port to show it is free. A race
        // lost once is chance, so the test then takes another port; three in a row are not.
        for (var attempt = 1; ; attempt++)
        {
            int port;
            using (var named = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                named.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)named.LocalEndPoint!).Port;
            }
            using var server = new HttpServer([$"http://127.0.0.1:{port}/", $"http://192.0.2.1:{port}/"], TheHost);

            var refused = Assert.Throws<IOException>(server.Start);
            if (refused.Message == "The port is in use." && attempt < 3)
                continue;

            Assert.Equal("The address 192.0.2.1 is not this machine's.", refused.Message);
            Assert.False(server.IsListening);
            Assert.Equal([$"http://127.0.0.1:{port}/", $"http://192.0.2.1:{port}/"], server.BaseUris);
            // Nothing of the server holds the port: another binds it. The other is a socket as the system makes it,
            // of no named protocol, which for a stream of this family is TCP. At the bind of a socket that names TCP,
            // .NET sets SO_REUSEADDR on Linux and macOS, and with it Linux binds a port again that another socket is
            // bound to and does not listen on: such a socket would not see what the server left behind.
            using var again = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                again.Bind(new IPEndPoint(IPAddress.Loopback, port));
                return;
            }
            catch (SocketException) when (attempt < 3)
            {
            }
        }
    }

    [Fact]
    public void AStartThatFails_AfterTheSystemChoseItsPort_LeavesTheAddressesAsTheyWereGiven()
    {
        // The port is chosen for the first address, and the start fails on the second (192.0.2.1 is an address for
        // documentation, no machine's). A server that did not start says no port it does not listen on.
        using var server = new HttpServer(["http://127.0.0.1:0/", "http://192.0.2.1:0/"], TheHost);

        var refused = Assert.Throws<IOException>(server.Start);

        Assert.Equal("The address 192.0.2.1 is not this machine's.", refused.Message);
        Assert.Equal(["http://127.0.0.1:0/", "http://192.0.2.1:0/"], server.BaseUris);
        Assert.False(server.IsListening);
    }

    [Fact]
    public void AStart_OnANameThatIsNotKnown_SaysTheName()
    {
        using var server = new HttpServer(["http://no-such-host.invalid:0/"], TheHost);

        var refused = Assert.Throws<IOException>(server.Start);

        Assert.Equal("The name no-such-host.invalid is not known.", refused.Message);
    }

    [Theory]
    [InlineData("https://localhost:3031/", "an https address needs a certificate")]
    [InlineData("ftp://localhost:3031/", "not an http address")]
    [InlineData("localhost:3031", "not an http address")]
    [InlineData("http://localhost:3031/sparql", "no path")]
    [InlineData("http://:3031/", "no host")]
    [InlineData("http://localhost:65536/", "the port is a number")]
    [InlineData("http://localhost:-1/", "the port is a number")]
    [InlineData("http://localhost:http/", "the port is a number")]
    [InlineData("http://[localhost]:3031/", "not an IPv6 address")]
    public void AnAddressThatIsNotAHostAndAPort_IsRefused_WhenTheServerIsMade(string address, string words)
    {
        var refused = Assert.Throws<ArgumentException>(() => new HttpServer([address], TheHost));

        Assert.Contains(words, refused.Message);
    }

    [Fact]
    public void NoAddress_IsRefused() =>
        Assert.Throws<ArgumentException>(() => new HttpServer([], TheHost));
}
