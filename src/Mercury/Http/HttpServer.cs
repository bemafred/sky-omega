// HttpServer.cs
// Mercury's own HTTP/1.1 server, on sockets (ADR-070): the one lifecycle of SparqlHttpServer and Mercury.Solid's
// SolidServer.
// No external dependencies, only BCL
// .NET 10 / C# 14

using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Net.Sockets;

namespace SkyOmega.Mercury.Http;

/// <summary>
/// An HTTP/1.1 server on one or more addresses, the same on every platform (ADR-070 D1). It reads each request whole
/// and strictly (<see cref="HttpConnection"/>), gives it to the server's respond function, and writes the bytes the
/// function returns. An exception the function lets out is answered with 500.
/// </summary>
/// <remarks>
/// <para>
/// <b>Addresses and names (D6).</b> A host to listen on is bound once, at the start: <c>localhost</c> is 127.0.0.1 and
/// ::1, an address is itself, any other name is the machine's addresses that it stands for, and <c>+</c> and <c>*</c>
/// are every address. A request is answered when its Host names a host the server listens on, or one of the names
/// given beside them, which are the names of what stands in front (a site in IIS, a cluster's ingress). Under
/// <c>+</c> and <c>*</c> every name is answered. A request under another name is refused with 400: a web page of
/// another site that points its own name at this machine reaches the socket, and not the store.
/// </para>
/// <para>
/// <b>HTTPS (D9).</b> A server given a certificate serves HTTPS on every address, and no HTTP beside it: each
/// connection begins with a TLS handshake, which is .NET's and the system's, and what is read and written after it is
/// the same. The server serves TLS 1.2 and TLS 1.3 and no older version, chooses no cipher, and offers HTTP/1.1 alone.
/// </para>
/// <para>
/// <b>Loopback has one name in three spellings.</b> A server that listens on a loopback address answers to
/// <c>localhost</c>, <c>127.0.0.1</c> and <c>[::1]</c> alike, whichever of them it was given: they say the same
/// thing, this machine from itself, and no page of another site can have one of them as its name.
/// </para>
/// <para>
/// <b>The stop (D7).</b> It stops taking connections and lets the responses in progress finish. A request that comes
/// on a kept connection meanwhile is answered 503. When the last response is written, every connection is closed in
/// order, and the stop returns when they have ended: what the responses read is closed after it, mercuryd's store
/// among it. The wait has no bound of its own: the bound is the service manager's, which then kills the process
/// (ADR-065 D3).
/// </para>
/// </remarks>
internal sealed class HttpServer : IDisposable, IAsyncDisposable
{
    private readonly (string Host, int Port)[] _addresses;
    private string[] _baseUris;
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _everyName;
    private readonly string _scheme;
    private static readonly string[] Loopback = ["localhost", "127.0.0.1", "[::1]"];
    private readonly List<Socket> _listening = [];
    private readonly List<Task> _accepting = [];
    private readonly Dictionary<HttpConnection, Task> _connections = [];
    private readonly TaskCompletionSource _stopBegun = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _quiet = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _responding;
    private readonly CancellationTokenSource _disposing = new();
    private Task? _stop;
    private bool _started;
    private volatile bool _stopping;
    private bool _disposed;

    /// <param name="baseUris">The addresses to listen on, at least one: <c>http://host:port/</c>, with or without the
    /// last slash. An address given twice is listened on once. Port 0 is a port the system chooses at the start, and
    /// <see cref="BaseUris"/> then says which.</param>
    /// <param name="respond">Sets the status and headers of the response to one request, and returns its body (for a
    /// HEAD request the server sends the body's length and not the body). Its token is cancelled when the request's
    /// client closes the connection (D5), and when the server is disposed; not when it stops.</param>
    /// <param name="names">Names the server answers to beside the hosts it listens on (D6).</param>
    /// <param name="limits">The limits of a request and a connection (D3); the defaults when null.</param>
    /// <param name="certificate">The certificate the server serves HTTPS with, with its key and the authority's
    /// intermediate certificates (D9); null, and it serves HTTP. Every address is then <c>https://host:port/</c>.
    /// </param>
    /// <exception cref="ArgumentException">No address, or one that is not an address of a host and a port, or one
    /// that is http where the server has a certificate, or https where it has none.</exception>
    public HttpServer(IEnumerable<string> baseUris, Func<HttpRequest, HttpResponse, CancellationToken, Task<byte[]>> respond,
        IEnumerable<string>? names = null, HttpLimits? limits = null, SslStreamCertificateContext? certificate = null)
    {
        ArgumentNullException.ThrowIfNull(baseUris);
        ArgumentNullException.ThrowIfNull(respond);
        _baseUris = baseUris
            .Select(uri => uri is null ? throw new ArgumentNullException(nameof(baseUris), "An address to listen on is null.")
                : uri.EndsWith('/') ? uri : uri + "/")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (_baseUris.Length == 0)
            throw new ArgumentException("A server needs an address to listen on.", nameof(baseUris));
        _scheme = certificate is null ? "http" : "https";
        _addresses = _baseUris.Select(HostAndPort).ToArray();
        if (certificate is not null)
        {
            Tls = new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificate,
                // The two versions in service. TLS 1.0 and 1.1 are withdrawn (RFC 8996), and a system left to choose
                // serves them still: macOS and Windows do, and Linux does where its OpenSSL is set to (ADR-070 Q8)
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                // HTTP/1.1 is what the server speaks; a client that offers only another protocol is told so in the handshake
                ApplicationProtocols = [SslApplicationProtocol.Http11],
                AllowRenegotiation = false,
            };
        }
        foreach (var (host, _) in _addresses)
        {
            if (host is "+" or "*")
                _everyName = true;
            else
                _names.Add(host);
        }
        foreach (var name in names ?? [])
            _names.Add(NameOf(name));
        Respond = respond;
        Limits = limits ?? new HttpLimits();
        Disposing = _disposing.Token;
    }

    /// <summary>
    /// The addresses the server listens on, each with its last slash, in the order given. Once the server has
    /// started, an address given with port 0 has the port the system chose.
    /// </summary>
    public IReadOnlyList<string> BaseUris => _baseUris;

    /// <summary>
    /// Whether the server takes connections: from its start until its stop begins.
    /// </summary>
    public bool IsListening => _started && !_stopping;

    internal Func<HttpRequest, HttpResponse, CancellationToken, Task<byte[]>> Respond { get; }

    internal HttpLimits Limits { get; }

    /// <summary>
    /// What the server's addresses begin with, and its requests' addresses: <c>https</c> with a certificate (D9),
    /// <c>http</c> without.
    /// </summary>
    internal string Scheme => _scheme;

    /// <summary>
    /// What a connection's TLS handshake is made with (D9); null when the server serves HTTP.
    /// </summary>
    internal SslServerAuthenticationOptions? Tls { get; }

    /// <summary>
    /// Whether the stop has begun.
    /// </summary>
    internal bool Stopping => _stopping;

    /// <summary>
    /// Ends when the stop begins: what a connection waits for beside the rest of a request.
    /// </summary>
    internal Task StopBegun => _stopBegun.Task;

    /// <summary>
    /// Ends when the stop has begun and no response is in progress: what a connection waits for beside its next
    /// request, and closes at.
    /// </summary>
    internal Task Quiet => _quiet.Task;

    /// <summary>
    /// A connection is about to make a response. False when the stop has begun: no response begins after it.
    /// </summary>
    /// <remarks>
    /// Under the lock that the stop begins under, so the stop knows of every response that began before it.
    /// </remarks>
    internal bool ResponseBegins()
    {
        lock (_connections)
        {
            if (_stopping)
                return false;
            _responding++;
            return true;
        }
    }

    /// <summary>
    /// A response that began has been written, or its client is gone.
    /// </summary>
    internal void ResponseEnded()
    {
        lock (_connections)
        {
            if (--_responding == 0 && _stopping)
                _quiet.TrySetResult();
        }
    }

    /// <summary>
    /// Cancelled when the server is disposed.
    /// </summary>
    internal CancellationToken Disposing { get; }

    /// <summary>
    /// Whether a request whose Host is this is the server's to answer (D6). The port is not compared: what stands in
    /// front has its own.
    /// </summary>
    internal bool Answers(string host) => _everyName || _names.Contains(NameOf(host));

    /// <summary>
    /// The name in a host, with or without a port: lower or upper case as given, and an IPv6 address in brackets, in
    /// the one form .NET writes it in.
    /// </summary>
    private static string NameOf(string host)
    {
        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            return end > 0 && IPAddress.TryParse(host[1..end], out var bracketed) ? $"[{bracketed}]" : host;
        }
        if (IPAddress.TryParse(host, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6)
            return $"[{address}]";
        var colon = host.LastIndexOf(':');
        return colon > 0 && host.AsSpan(colon + 1).IndexOfAnyExceptInRange('0', '9') < 0 ? host[..colon] : host;
    }

    private (string Host, int Port) HostAndPort(string uri)
    {
        var https = uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!https && !uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{uri}' is not an http address.");
        if (https && _scheme == "http")
            throw new ArgumentException($"'{uri}': an https address needs a certificate, and the server was given none.");
        if (!https && _scheme == "https")
            throw new ArgumentException($"'{uri}': a server with a certificate serves https alone, on every address.");
        var authority = uri[(_scheme.Length + "://".Length)..^1];
        if (authority.Contains('/'))
            throw new ArgumentException($"'{uri}': an address to listen on has a host and a port, and no path.");

        var host = authority;
        var port = 80;
        var colon = authority.LastIndexOf(':');
        if (colon >= 0 && !authority.EndsWith(']'))
        {
            if (!int.TryParse(authority.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port)
                || port > IPEndPoint.MaxPort)
                throw new ArgumentException($"'{uri}': the port is a number from 0 to {IPEndPoint.MaxPort}.");
            host = authority[..colon];
        }
        if (host.Length == 0)
            throw new ArgumentException($"'{uri}' has no host.");
        if (host.StartsWith('[') && !(host.EndsWith(']') && IPAddress.TryParse(host[1..^1], out _)))
            throw new ArgumentException($"'{uri}': what stands in brackets is not an IPv6 address.");
        return (host is "+" or "*" ? host : NameOf(host), port);
    }

    /// <summary>
    /// Binds every address, and begins to take connections. A start that fails on any address fails whole, and leaves
    /// none listening.
    /// </summary>
    /// <exception cref="IOException">The server cannot listen on one of its addresses (D8). "The port is in use.",
    /// the same on every platform, when it is; a host that is not known or is not the machine's is said by its name;
    /// any other refusal is in the system's words. The inner exception is the system's.</exception>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
            throw new InvalidOperationException("The server has started; a stopped server is not started again.");

        // Every address first: it holds the others on its port, and would be refused once one of them is bound.
        var order = Enumerable.Range(0, _addresses.Length).OrderBy(i => _addresses[i].Host switch
        {
            "+" or "*" or "[::]" => 0,
            "0.0.0.0" => 1,
            _ => 2,
        }).ToArray();
        var aPortToChoose = _addresses.Any(address => address.Port == 0);
        for (var attempt = 1; ; attempt++)
        {
            var bound = new List<Socket>();
            var baseUris = (string[])_baseUris.Clone();
            var chosen = 0;
            try
            {
                foreach (var i in order)
                {
                    var (host, port) = _addresses[i];
                    if (port != 0)
                    {
                        Bind(host, port, bound);
                        continue;
                    }
                    chosen = Bind(host, chosen, bound);
                    baseUris[i] = $"{_scheme}://{host}:{chosen.ToString(CultureInfo.InvariantCulture)}/";
                }
                foreach (var socket in bound)
                {
                    try
                    {
                        socket.Listen(512);
                    }
                    catch (SocketException refused)
                    {
                        throw Refusal(socket.LocalEndPoint!.ToString()!, refused);
                    }
                }
            }
            catch (Exception failed)
            {
                foreach (var socket in bound)
                    socket.Dispose();
                // The port the system chose for one address can be taken on the next: the system then chooses again.
                if (aPortToChoose && attempt < 8 && failed is IOException
                    { InnerException: SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } })
                    continue;
                throw;
            }

            // Loopback has one name in three spellings (D6)
            if (bound.Any(socket => IPAddress.IsLoopback(((IPEndPoint)socket.LocalEndPoint!).Address)))
                _names.UnionWith(Loopback);
            _listening.AddRange(bound);
            _baseUris = baseUris;
            _started = true;
            foreach (var socket in bound)
                _accepting.Add(AcceptAsync(socket));
            return;
        }
    }

    /// <summary>
    /// Binds a socket on each address the host stands for, on one port, and returns the port: the one the system
    /// chose for the host's first address when <paramref name="port"/> is 0.
    /// </summary>
    /// <remarks>
    /// An address is bound once: one that another host of the server already holds on the port is passed by, so
    /// <c>localhost</c> and <c>127.0.0.1</c> are listened on together, and so is any host beside <c>+</c>.
    /// <para>
    /// A name can stand for addresses the machine does not have: <c>localhost</c> for ::1 where IPv6 is off, a DNS name
    /// for an address of another family. Those are passed by too, and the name is refused only when none of its
    /// addresses is the machine's. An address given as itself must be the machine's.
    /// </para>
    /// </remarks>
    private static int Bind(string host, int port, List<Socket> bound)
    {
        IPAddress[] addresses;
        var aName = false;
        if (host is "+" or "*")
            addresses = [Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any];
        else if (IPAddress.TryParse(host.Trim('[', ']'), out var address))
            addresses = [address];
        else
        {
            aName = true;
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                addresses = [IPAddress.Loopback, IPAddress.IPv6Loopback];
            else
            {
                try
                {
                    addresses = Dns.GetHostAddresses(host);
                }
                catch (SocketException unknown)
                {
                    throw new IOException($"The name {host} is not known.", unknown);
                }
            }
        }

        var listenedOn = false;
        SocketException? notTheMachines = null;
        foreach (var address in addresses)
        {
            if (port != 0 && bound.Any(socket => Holds((IPEndPoint)socket.LocalEndPoint!, address, port)))
            {
                listenedOn = true;
                continue;
            }
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                // Every address is those of both families, where the machine has both
                if (address.Equals(IPAddress.IPv6Any))
                    socket.DualMode = true;
                // On Windows another process could otherwise bind the same port beside this one, and take its
                // connections.
                if (OperatingSystem.IsWindows())
                    socket.ExclusiveAddressUse = true;
                socket.Bind(new IPEndPoint(address, port));
            }
            catch (SocketException refused)
            {
                socket.Dispose();
                if (aName && refused.SocketErrorCode is SocketError.AddressNotAvailable or SocketError.AddressFamilyNotSupported)
                {
                    notTheMachines = refused;
                    continue;
                }
                throw Refusal(host, refused);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
            bound.Add(socket);
            port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            listenedOn = true;
        }
        if (!listenedOn)
            throw new IOException($"The name {host} is not an address of this machine.", notTheMachines);
        return port;
    }

    /// <summary>
    /// Whether a socket bound at <paramref name="held"/> takes the connections to <paramref name="address"/> on
    /// <paramref name="port"/>: it is bound on that address, or on every address.
    /// </summary>
    private static bool Holds(IPEndPoint held, IPAddress address, int port) => held.Port == port
        && (held.Address.Equals(address)
            || held.Address.Equals(IPAddress.IPv6Any)
            || (held.Address.Equals(IPAddress.Any) && address.AddressFamily == AddressFamily.InterNetwork));

    /// <summary>
    /// Why the server cannot listen (D8), in Mercury's words where the reason is a known one.
    /// </summary>
    private static IOException Refusal(string host, SocketException refused) => new(refused.SocketErrorCode switch
    {
        SocketError.AddressAlreadyInUse => "The port is in use.",
        SocketError.AddressNotAvailable => $"The address {host} is not this machine's.",
        _ => refused.Message,
    }, refused);

    private async Task AcceptAsync(Socket listening)
    {
        while (true)
        {
            Socket accepted;
            try
            {
                accepted = await listening.AcceptAsync().ConfigureAwait(false);
            }
            catch (Exception) when (_stopping)
            {
                // The stop closed the socket, which ends this wait with the socket's exception, whichever it is.
                return;
            }
            catch (SocketException)
            {
                // The connection ended while it was accepted, or the process has no descriptor left for it. A
                // descriptor comes back when a connection ends, so that is waited for; with none of its own the server
                // can only wait a moment and ask again.
                Task[] connections;
                lock (_connections)
                    connections = [.. _connections.Values];
                await Task.WhenAny([.. connections, StopBegun, Task.Delay(TimeSpan.FromMilliseconds(100))])
                    .ConfigureAwait(false);
                continue;
            }

            // A connection begins under the lock that the stop takes its list under, so the stop waits for each one
            // that began before it, and none begins after it.
            lock (_connections)
            {
                if (_stopping)
                {
                    accepted.Dispose();
                    continue;
                }
                var connection = new HttpConnection(this, accepted);
                var running = Task.Run(connection.RunAsync);
                _connections.Add(connection, running);
                _ = running.ContinueWith(_ => { lock (_connections) _connections.Remove(connection); },
                    TaskScheduler.Default);
            }
        }
    }

    /// <summary>
    /// Stops taking connections, waits for the responses in progress and for every connection's close in order, and
    /// returns then (the class's remarks). A stopped server is not started again.
    /// </summary>
    public Task StopAsync()
    {
        lock (_connections)
        {
            if (!_started)
                return Task.CompletedTask;
            return _stop ??= StopOnceAsync();
        }
    }

    private async Task StopOnceAsync()
    {
        Task[] connections;
        lock (_connections)
        {
            _stopping = true;
            connections = [.. _connections.Values];
            if (_responding == 0)
                _quiet.TrySetResult();
        }
        _stopBegun.TrySetResult();
        foreach (var socket in _listening)
            socket.Dispose();
        await Task.WhenAll(_accepting).ConfigureAwait(false);
        await Task.WhenAll(connections).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends the server at once: the listening sockets and every connection are closed as they are, and the token of
    /// each response in progress is cancelled. Nothing is waited for.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        HttpConnection[] connections;
        lock (_connections)
        {
            _stopping = true;
            connections = [.. _connections.Keys];
        }
        _stopBegun.TrySetResult();
        _quiet.TrySetResult();
        _disposing.Cancel();
        foreach (var socket in _listening)
            socket.Dispose();
        foreach (var connection in connections)
            connection.Abort();
        _disposing.Dispose();
    }

    /// <summary>
    /// Stops the server (<see cref="StopAsync"/>), and disposes it then.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAsync().ConfigureAwait(false);
        Dispose();
    }
}
