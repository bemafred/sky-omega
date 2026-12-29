// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SkyOmega.Mercury.Tests.Fixtures;

/// <summary>
/// One response as it came on a connection: the status line's code and words, the headers by name, and the body.
/// </summary>
internal sealed record WireResponse(int Status, string Reason, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>
/// A client that writes the bytes of its connection itself and reads the server's as they come. A test of how the
/// server reads a request sends what no HTTP client would send, and a test of how the server closes a connection
/// reads the connection's end; HttpClient lets a test do neither.
/// </summary>
/// <remarks>
/// A read that gets nothing for <see cref="Patience"/> fails its test, so a server that does not answer fails a test
/// and does not hang it.
/// </remarks>
internal sealed class WireClient : IDisposable
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly Socket _socket;
    private readonly List<byte> _held = [];
    private readonly byte[] _chunk = new byte[64 * 1024];

    private WireClient(Socket socket) => _socket = socket;

    /// <summary>
    /// Connects to a port of this machine, on 127.0.0.1 unless another address is given.
    /// </summary>
    public static async Task<WireClient> ConnectAsync(int port, CancellationToken ct, IPAddress? address = null)
    {
        address ??= IPAddress.Loopback;
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), ct);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        return new WireClient(socket);
    }

    /// <summary>
    /// Sends the text as bytes, one byte for each character.
    /// </summary>
    public async Task SendAsync(string text, CancellationToken ct) => await SendAsync(Encoding.Latin1.GetBytes(text), ct);

    public async Task SendAsync(byte[] bytes, CancellationToken ct)
    {
        var sent = 0;
        while (sent < bytes.Length)
            sent += await _socket.SendAsync(bytes.AsMemory(sent), ct);
    }

    /// <summary>
    /// Reads more from the connection. False when the server has closed its side.
    /// </summary>
    /// <exception cref="SocketException">The connection was reset.</exception>
    private async Task<bool> MoreAsync(CancellationToken ct)
    {
        var read = await _socket.ReceiveAsync(_chunk.AsMemory(), ct).AsTask().WaitAsync(Patience, ct);
        _held.AddRange(_chunk.AsSpan(0, read));
        return read > 0;
    }

    /// <summary>
    /// Reads the next response: its head, and as many bytes of body as its Content-Length says.
    /// </summary>
    /// <param name="toAHead">The response answers a HEAD request, so its length is not followed by a body.</param>
    public async Task<WireResponse> ReadResponseAsync(CancellationToken ct, bool toAHead = false)
    {
        int headLength;
        while ((headLength = Encoding.Latin1.GetString(_held.ToArray()).IndexOf("\r\n\r\n", StringComparison.Ordinal)) < 0)
            if (!await MoreAsync(ct))
                throw new EndOfStreamException($"The server closed the connection before a response's head had come. What came: '{Encoding.Latin1.GetString(_held.ToArray())}'");
        var lines = Encoding.Latin1.GetString(_held.GetRange(0, headLength).ToArray()).Split("\r\n");
        _held.RemoveRange(0, headLength + 4);

        var status = lines[0].Split(' ', 3);
        // A response begins where the one before it ended: bytes between them, a body that should not have been sent,
        // are not passed over.
        if (status.Length != 3 || status[0] != "HTTP/1.1")
            throw new InvalidDataException($"A response begins with 'HTTP/1.1', a status and a reason, and this one with '{lines[0]}'.");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            headers[line[..colon]] = line[(colon + 2)..];
        }

        var length = !toAHead && headers.TryGetValue("Content-Length", out var given) ? int.Parse(given) : 0;
        while (_held.Count < length)
            if (!await MoreAsync(ct))
                throw new EndOfStreamException($"The server closed the connection after {_held.Count} of a body's {length} bytes.");
        var body = Encoding.UTF8.GetString(_held.GetRange(0, length).ToArray());
        _held.RemoveRange(0, length);
        return new WireResponse(int.Parse(status[1]), status[2], headers, body);
    }

    /// <summary>
    /// Reads the connection's end. True when the server closed its side in order and nothing came before it; false
    /// when bytes came, which are kept for the next read.
    /// </summary>
    /// <exception cref="SocketException">The connection was reset: the server let it go with bytes unread.</exception>
    public async Task<bool> ReadsTheEndAsync(CancellationToken ct) => _held.Count == 0 && !await MoreAsync(ct);

    /// <summary>
    /// Closes the client's side of the connection: the server reads the end.
    /// </summary>
    public void Leave() => _socket.Shutdown(SocketShutdown.Send);

    public void Dispose() => _socket.Dispose();
}
