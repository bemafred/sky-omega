// HttpConnection.cs
// One connection of HttpServer: its requests read strictly, one at a time, and its responses written.
// No external dependencies, only BCL
// .NET 10 / C# 14

using System.Diagnostics;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace SkyOmega.Mercury.Http;

/// <summary>
/// One connection of an <see cref="HttpServer"/>. Its requests are read one at a time, as RFC 9112 says and no other
/// way (ADR-070 D2), each within the server's limits (D3); each is answered in turn, with its length (D4), and nothing
/// is remembered from one to the next: behind a web server one connection carries the requests of many clients.
/// </summary>
/// <remarks>
/// <para>
/// <b>Strictly.</b> What stands in front of Mercury, a web server or a proxy, reads each request too. Where the two
/// would read one request differently, a request can be hidden in another. So a request that RFC 9112 does not
/// describe is refused, with a status and words that say why, and its connection is closed: after it the bytes on
/// the connection have no meaning that both ends agree on.
/// </para>
/// <para>
/// <b>One read.</b> The connection has at most one read in progress, and it is never abandoned: a wait for it can
/// end, at a limit or at the stop, and the read stays, and gives its bytes to whoever waits for it next. While a
/// response is made the read is what sees the client leave (D5).
/// </para>
/// <para>
/// <b>HTTPS (D9).</b> Under a server that has a certificate the connection begins with a TLS handshake, and reads
/// and writes through it from then on. Everything above is the same.
/// </para>
/// </remarks>
internal sealed class HttpConnection
{
    private readonly HttpServer _server;
    private readonly Socket _socket;
    private Stream _stream;
    private readonly byte[] _buffer;
    private int _start;
    private int _end;
    private Task<int>? _reading;
    private bool _answersWithoutBody;

    public HttpConnection(HttpServer server, Socket socket)
    {
        _server = server;
        _socket = socket;
        _socket.NoDelay = true;
        _stream = new NetworkStream(socket, ownsSocket: true);
        _buffer = new byte[server.Limits.Head];
    }

    /// <summary>
    /// A request the connection does not take: the status and the words it is answered with.
    /// </summary>
    private sealed class Refused(int statusCode, string statusDescription, string message) : Exception(message)
    {
        public int StatusCode => statusCode;
        public string StatusDescription => statusDescription;
    }

    /// <summary>
    /// Ends the connection as it is, with no close in order: the server's disposal.
    /// </summary>
    public void Abort() => _stream.Dispose();

    /// <summary>
    /// Reads and answers the connection's requests until one of the two ends it, then closes it.
    /// </summary>
    public async Task RunAsync()
    {
        try
        {
            if (_server.Tls is { } tls && !await HandshakeAsync(tls).ConfigureAwait(false))
                return;
            var refusedARequest = false;
            while (await NextRequestComesAsync().ConfigureAwait(false))
            {
                var response = new HttpResponse();
                HttpRequest request;
                try
                {
                    request = await ReadRequestAsync().ConfigureAwait(false);
                }
                catch (Refused refused)
                {
                    var why = response.Error(refused.StatusCode, refused.StatusDescription, refused.Message);
                    await WriteAsync(response, why, close: true).ConfigureAwait(false);
                    refusedARequest = true;
                    break;
                }

                if (!_server.ResponseBegins())
                {
                    await WriteAsync(response, response.Error(503, "Service Unavailable", Stopping), close: true)
                        .ConfigureAwait(false);
                    break;
                }
                bool close;
                try
                {
                    var body = await RespondAsync(request, response).ConfigureAwait(false);
                    if (body is null)
                        return;
                    close = _server.Stopping || SaysClose(request.Headers["Connection"]);
                    await WriteAsync(response, body, close).ConfigureAwait(false);
                }
                finally
                {
                    _server.ResponseEnded();
                }
                if (close)
                    break;
            }
            await CloseInOrderAsync(refusedARequest).ConfigureAwait(false);
        }
        catch (Exception gone) when (gone is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The client is gone or takes nothing, or the server was disposed: there is nobody to answer.
        }
        finally
        {
            _stream.Dispose();
            // A read still in progress ends with the connection, and its exception is nobody's
            _ = _reading?.ContinueWith(static ended => _ = ended.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private const string Stopping = "The server is stopping.";

    /// <summary>
    /// The TLS handshake that an HTTPS connection begins with (D9). It has the time a request's headers have, and it
    /// ends when the stop begins. False when there is no encrypted connection after it: the client spoke something
    /// else, plain HTTP among it, or offered nothing the system's TLS accepts, or was too slow, or the server stops.
    /// There is nobody to say so to.
    /// </summary>
    private async Task<bool> HandshakeAsync(SslServerAuthenticationOptions tls)
    {
        var encrypted = new SslStream(_stream, leaveInnerStreamOpen: false);
        _stream = encrypted;
        using var arrival = new CancellationTokenSource(_server.Limits.Arrival);
        var handshake = encrypted.AuthenticateAsServerAsync(tls, arrival.Token);
        if (await Task.WhenAny(handshake, _server.StopBegun).ConfigureAwait(false) != handshake)
        {
            // The handshake ends with the connection, and its exception is nobody's
            encrypted.Dispose();
            _ = handshake.ContinueWith(static ended => _ = ended.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return false;
        }
        try
        {
            await handshake.ConfigureAwait(false);
            return true;
        }
        catch (Exception refused) when (refused is AuthenticationException or IOException or SocketException
            or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }

    private static bool SaysClose(string? connection)
    {
        foreach (var option in (connection ?? "").Split(','))
            if (option.Trim().Equals("close", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// The connection's one read (the class's remarks): the one in progress, or a new one into the buffer's free end.
    /// </summary>
    private Task<int> Reading()
    {
        if (_reading is not null)
            return _reading;
        if (_start == _end)
            _start = _end = 0;
        else if (_end == _buffer.Length)
        {
            Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }
        Debug.Assert(_end < _buffer.Length, "A read into a full buffer returns 0, which is how a closed connection reads.");
        return _reading = _stream.ReadAsync(_buffer.AsMemory(_end)).AsTask();
    }

    /// <summary>
    /// Takes what the read that has ended read. False when it read nothing: the client has closed its side.
    /// </summary>
    private bool Took(int read)
    {
        _reading = null;
        _end += read;
        return read > 0;
    }

    /// <summary>
    /// Waits for the first byte of the connection's next request. False when none will be read: the client closed
    /// the connection, no request came within the idle limit, or the server stopped and its last response is written.
    /// </summary>
    private async Task<bool> NextRequestComesAsync()
    {
        var emptyLines = 0;
        while (true)
        {
            // Empty lines before a request are passed over (RFC 9112 2.2): some clients end a body with one.
            while (_end - _start >= 2 && _buffer[_start] == '\r' && _buffer[_start + 1] == '\n')
            {
                _start += 2;
                if ((emptyLines += 2) > _server.Limits.Head)
                    return false;
            }
            if (_end > _start && !(_end - _start == 1 && _buffer[_start] == '\r'))
                return true;
            var reading = Reading();
            try
            {
                await Task.WhenAny(reading, _server.Quiet).WaitAsync(_server.Limits.Idle).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return false;
            }
            if (!reading.IsCompleted || !Took(await reading.ConfigureAwait(false)))
                return false;
        }
    }

    /// <summary>
    /// Waits for more of a request that has begun to arrive.
    /// </summary>
    /// <exception cref="Refused">408 when nothing arrives within the limit; 503 when the stop begins first.</exception>
    /// <exception cref="EndOfStreamException">The client closed the connection in the middle of its request.</exception>
    private async Task MoreAsync(TimeSpan limit)
    {
        var reading = Reading();
        try
        {
            await Task.WhenAny(reading, _server.StopBegun).WaitAsync(limit < TimeSpan.Zero ? TimeSpan.Zero : limit)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new Refused(408, "Request Timeout",
                $"The request did not arrive: its line and headers have {Seconds(_server.Limits.Arrival)} s, and so has each part of its body.");
        }
        if (!reading.IsCompleted)
            throw new Refused(503, "Service Unavailable", Stopping);
        if (!Took(await reading.ConfigureAwait(false)))
            throw new EndOfStreamException();
    }

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads one request whole: its line, its headers and its body.
    /// </summary>
    private async Task<HttpRequest> ReadRequestAsync()
    {
        _answersWithoutBody = false;
        var began = Stopwatch.GetTimestamp();
        int headLength;
        while ((headLength = _buffer.AsSpan(_start, _end - _start).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (_end - _start >= _buffer.Length)
                throw new Refused(431, "Request Header Fields Too Large",
                    $"A request's line and headers are at most {_buffer.Length} bytes.");
            await MoreAsync(_server.Limits.Arrival - Stopwatch.GetElapsedTime(began)).ConfigureAwait(false);
        }
        var lines = Encoding.Latin1.GetString(_buffer, _start, headLength).Split("\r\n");
        _start += headLength + 4;

        // The request line (RFC 9112 3): a method, a target and the version, with one space between.
        var parts = lines[0].Split(' ');
        if (parts.Length == 3 && parts[2].Length == 8 && parts[2].StartsWith("HTTP/", StringComparison.Ordinal)
            && char.IsAsciiDigit(parts[2][5]) && parts[2][6] == '.' && char.IsAsciiDigit(parts[2][7])
            && parts[2] != "HTTP/1.1")
            throw new Refused(505, "HTTP Version Not Supported", $"This server speaks HTTP/1.1, and the request is {parts[2]}.");
        if (parts.Length != 3 || parts[2] != "HTTP/1.1" || !HttpHeaders.IsName(parts[0]))
            throw new Refused(400, "Bad Request",
                "A request begins with a line of a method, a target and HTTP/1.1, with one space between them.");
        var method = parts[0];
        var target = parts[1];
        _answersWithoutBody = method == "HEAD";
        if (target.AsSpan().IndexOfAnyExceptInRange('!', '~') >= 0)
            throw new Refused(400, "Bad Request", "A request's target is visible ASCII characters, with the others percent-encoded.");

        // The headers (RFC 9112 5): a name, a colon and a value on one line. A line that continues another, and a
        // space before the colon, are how one reader sees a header where another sees none.
        var headers = new HttpHeaders();
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            var value = colon < 0 ? "" : lines[i][(colon + 1)..].Trim(' ', '\t');
            if (colon < 0 || !HttpHeaders.IsName(lines[i].AsSpan(0, colon)) || !HttpHeaders.IsValue(value))
                throw new Refused(400, "Bad Request",
                    "A header is a name, a colon and a value on one line, with no space before the colon and no control character.");
            headers.Add(lines[i][..colon], value);
        }

        // The address (RFC 9112 3.2): the target, or the Host and the target.
        if (headers.Count("Host") != 1)
            throw new Refused(400, "Bad Request", "A request has one Host header.");
        var host = headers["Host"]!;
        // An address of the server's own kind: https where it serves HTTPS (D9)
        var kind = _server.Scheme + "://";
        if (target.StartsWith(kind, StringComparison.OrdinalIgnoreCase))
        {
            var path = target.IndexOf('/', kind.Length);
            host = path < 0 ? target[kind.Length..] : target[kind.Length..path];
            target = path < 0 ? "/" : target[path..];
        }
        if (!target.StartsWith('/'))
            throw new Refused(400, "Bad Request", $"A request's target is a path that begins with a slash, or an {_server.Scheme} address.");
        if (!_server.Answers(host))
            throw new Refused(400, "Bad Request", $"This endpoint is not {host}: the request's Host names another.");
        if (host.Length == 0 || host.AsSpan().IndexOfAny("/?#@ \t") >= 0
            || !Uri.TryCreate($"{kind}{host}{target}", UriKind.Absolute, out var url))
            throw new Refused(400, "Bad Request", "A request's Host is a name or an address, with or without a port.");

        // The body's length (RFC 9112 6): a Content-Length, or the chunked coding, and never both.
        var coding = headers["Transfer-Encoding"];
        long length = 0;
        if (headers["Content-Length"] is not null)
        {
            if (coding is not null)
                throw new Refused(400, "Bad Request", "A request has a Content-Length or a Transfer-Encoding, not both.");
            var first = true;
            foreach (var field in headers.Fields)
            {
                if (!field.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!long.TryParse(field.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var given)
                    || (!first && given != length))
                    throw new Refused(400, "Bad Request", "A request's Content-Length is one number of bytes.");
                length = given;
                first = false;
            }
        }
        if (coding is not null && !coding.Equals("chunked", StringComparison.OrdinalIgnoreCase))
            throw new Refused(501, "Not Implemented", $"The only Transfer-Encoding this server reads is chunked, and the request's is {coding}.");
        if (length > _server.Limits.Body)
            throw new Refused(413, "Content Too Large", TooLarge);

        if (headers["Expect"] is { } expectation)
        {
            if (!expectation.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
                throw new Refused(417, "Expectation Failed", $"The only expectation this server meets is 100-continue, and the request's is {expectation}.");
            if (coding is not null || length > 0)
                await SendAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray()).ConfigureAwait(false);
        }

        var body = new MemoryStream();
        if (coding is not null)
            await ReadChunksAsync(body).ConfigureAwait(false);
        else
            await ReadAsync(body, length).ConfigureAwait(false);
        body.Position = 0;
        return new HttpRequest(method, url, headers, body);
    }

    private string TooLarge => $"A request's body is at most {_server.Limits.Body.ToString(CultureInfo.InvariantCulture)} bytes.";

    /// <summary>
    /// Reads the next bytes of a body, as many as are asked for.
    /// </summary>
    private async Task ReadAsync(MemoryStream body, long count)
    {
        while (count > 0)
        {
            if (_start == _end)
                await MoreAsync(_server.Limits.Arrival).ConfigureAwait(false);
            var arrived = (int)Math.Min(count, _end - _start);
            body.Write(_buffer, _start, arrived);
            _start += arrived;
            count -= arrived;
        }
    }

    /// <summary>
    /// Reads the next line of a chunked body, without its line end.
    /// </summary>
    private async Task<string> ReadLineAsync()
    {
        int length;
        while ((length = _buffer.AsSpan(_start, _end - _start).IndexOf("\r\n"u8)) < 0)
        {
            if (_end - _start >= _buffer.Length)
                throw new Refused(400, "Bad Request", $"A line of a chunked body is at most {_buffer.Length} bytes.");
            await MoreAsync(_server.Limits.Arrival).ConfigureAwait(false);
        }
        var line = Encoding.Latin1.GetString(_buffer, _start, length);
        _start += length + 2;
        return line;
    }

    /// <summary>
    /// Reads a body in the chunked coding (RFC 9112 7.1): each chunk is its size in hex on a line, its bytes and a
    /// line end; a chunk of size 0 ends them, and after it come the trailer's lines and an empty line. What a chunk's
    /// line says after its size, and the trailer, are read and not used.
    /// </summary>
    private async Task ReadChunksAsync(MemoryStream body)
    {
        while (true)
        {
            var line = await ReadLineAsync().ConfigureAwait(false);
            var semicolon = line.IndexOf(';');
            var hex = semicolon < 0 ? line : line[..semicolon];
            if (hex.Length is 0 or > 15 || !long.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size)
                || !HttpHeaders.IsValue(line))
                throw new Refused(400, "Bad Request", "A chunk begins with a line of its size in hex.");
            if (size == 0)
                break;
            if (body.Length + size > _server.Limits.Body)
                throw new Refused(413, "Content Too Large", TooLarge);
            await ReadAsync(body, size).ConfigureAwait(false);
            if (await ReadLineAsync().ConfigureAwait(false) != "")
                throw new Refused(400, "Bad Request", "A chunk's bytes end with a line end.");
        }

        var trailer = 0;
        while (await ReadLineAsync().ConfigureAwait(false) is { Length: > 0 } field)
        {
            if ((trailer += field.Length + 2) > _buffer.Length)
                throw new Refused(431, "Request Header Fields Too Large", $"A chunked body's trailer is at most {_buffer.Length} bytes.");
        }
    }

    /// <summary>
    /// Has the server's respond function make the response, and watches the connection meanwhile. When the client
    /// closes it, the function's token is cancelled (D5), the function is waited for, since what it reads is closed
    /// after it, and null is returned: there is nobody to answer.
    /// </summary>
    private async Task<byte[]?> RespondAsync(HttpRequest request, HttpResponse response)
    {
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(_server.Disposing);
        var responding = Task.Run(() => _server.Respond(request, response, leaving.Token));
        var left = false;

        // What arrives while the response is made is the next request, and it waits in the buffer; when the buffer is
        // full of it, the connection is no longer watched.
        while (!left && (_reading is not null || _end - _start < _buffer.Length))
        {
            var reading = Reading();
            if (await Task.WhenAny(responding, reading).ConfigureAwait(false) != reading)
                break;
            try
            {
                left = !Took(await reading.ConfigureAwait(false));
            }
            catch (Exception gone) when (gone is IOException or SocketException or ObjectDisposedException)
            {
                left = true;
            }
        }
        if (left)
            leaving.Cancel();

        byte[] body;
        try
        {
            body = await responding.ConfigureAwait(false);
        }
        catch (Exception failed)
        {
            body = response.Error(500, "Internal Server Error", failed.Message);
        }
        return left ? null : body;
    }

    /// <summary>
    /// Writes a response: its status, its headers, its length, and its body unless the request was a HEAD or the
    /// status has none.
    /// </summary>
    private async Task WriteAsync(HttpResponse response, byte[] body, bool close)
    {
        if (response.Headers["Content-Length"] is not null || response.Headers["Transfer-Encoding"] is not null
            || response.Headers["Connection"] is not null
            || !HttpHeaders.IsValue(response.ContentType) || !HttpHeaders.IsValue(response.StatusDescription))
        {
            response = new HttpResponse();
            body = response.Error(500, "Internal Server Error",
                "The response could not be sent: it says its own length or connection, or its status or content type has a line end.");
        }

        var status = response.StatusCode;
        var head = new StringBuilder(256);
        head.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(response.StatusDescription ?? HttpResponse.ReasonOf(status)).Append("\r\n");
        head.Append("Date: ").Append(DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture)).Append("\r\n");
        if (response.ContentType is { } contentType)
            head.Append("Content-Type: ").Append(contentType).Append("\r\n");
        foreach (var field in response.Headers.Fields)
            head.Append(field.Key).Append(": ").Append(field.Value).Append("\r\n");
        // A 204 and a 304 have no body, and a 204 says no length (RFC 9110 8.6).
        if (status is not (204 or 304))
            head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if (close)
            head.Append("Connection: close\r\n");
        head.Append("\r\n");

        var headBytes = Encoding.Latin1.GetBytes(head.ToString());
        if (_answersWithoutBody || status is 204 or 304)
            await SendAsync(headBytes).ConfigureAwait(false);
        else if (body.Length <= 16 * 1024)
        {
            // A small response goes out whole, in one write
            var whole = new byte[headBytes.Length + body.Length];
            headBytes.CopyTo(whole, 0);
            body.CopyTo(whole, headBytes.Length);
            await SendAsync(whole).ConfigureAwait(false);
        }
        else
        {
            await SendAsync(headBytes).ConfigureAwait(false);
            await SendAsync(body).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sends bytes to the client, in parts that each have a time to be taken in (<see cref="HttpLimits.Departure"/>).
    /// </summary>
    /// <exception cref="OperationCanceledException">The client did not take a part in its time.</exception>
    private async Task SendAsync(ReadOnlyMemory<byte> bytes)
    {
        using var taken = new CancellationTokenSource();
        for (var sent = 0; sent < bytes.Length;)
        {
            var part = bytes.Slice(sent, Math.Min(64 * 1024, bytes.Length - sent));
            taken.CancelAfter(_server.Limits.Departure);
            await _stream.WriteAsync(part, taken.Token).ConfigureAwait(false);
            sent += part.Length;
        }
    }

    /// <summary>
    /// The server's own close of the connection: its side is closed first, so the client reads the connection's end
    /// after the last response. A connection whose requests were all read is then let go. After a refusal the client
    /// may still be sending what the server did not read; a connection let go with bytes unread is reset, and a reset
    /// can take the refusal from a client that has not read it yet. So what still comes is read and dropped until the
    /// client closes too, or the time for it is up (<see cref="HttpLimits.Close"/>).
    /// </summary>
    private async Task CloseInOrderAsync(bool afterARefusal)
    {
        // TLS has an end of its own, which tells the client that nothing was cut off
        if (_stream is SslStream encrypted)
        {
            try
            {
                await encrypted.ShutdownAsync().WaitAsync(_server.Limits.Close).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return;
            }
        }
        _socket.Shutdown(SocketShutdown.Send);
        if (!afterARefusal)
            return;
        var began = Stopwatch.GetTimestamp();
        while (true)
        {
            _start = _end;
            var left = _server.Limits.Close - Stopwatch.GetElapsedTime(began);
            if (left <= TimeSpan.Zero)
                return;
            try
            {
                if (!Took(await Reading().WaitAsync(left).ConfigureAwait(false)))
                    return;
            }
            catch (TimeoutException)
            {
                return;
            }
        }
    }
}
