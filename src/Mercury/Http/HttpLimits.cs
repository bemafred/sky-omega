// HttpLimits.cs
// What HttpServer takes of one request and one connection (ADR-070 D3).
// No external dependencies, only BCL
// .NET 10 / C# 14

namespace SkyOmega.Mercury.Http;

/// <summary>
/// The limits of <see cref="HttpServer"/> (ADR-070 D3). A request that passes one is answered with the status that
/// names it, in words that say the limit, and its connection is closed.
/// </summary>
internal sealed record HttpLimits
{
    /// <summary>
    /// The bytes of a request's line and headers, with the empty line that ends them. Past it: 431.
    /// </summary>
    public int Head { get; init; } = 16 * 1024;

    /// <summary>
    /// The bytes of a request's body. Past it: 413.
    /// </summary>
    public long Body { get; init; } = 16 * 1024 * 1024;

    /// <summary>
    /// The time a request's line and headers have to arrive in, from their first byte, and the time a body's next
    /// bytes have to arrive in. Past it: 408.
    /// </summary>
    public TimeSpan Arrival { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The time a client has to take the next part of a response in (64 KiB). Past it the connection is ended as it
    /// is: a client that asks and then takes nothing would hold its response, and a stop that waits for that
    /// response, for ever.
    /// </summary>
    public TimeSpan Departure { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The time a connection is kept while no request comes on it. Past it the connection is closed.
    /// </summary>
    public TimeSpan Idle { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The time a connection waits for its client to close, after the server has refused a request on it and closed
    /// its own side. The server drops what still arrives meanwhile: a connection let go with bytes unread is reset,
    /// and a reset can take the refusal from a client that has not read it yet.
    /// </summary>
    public TimeSpan Close { get; init; } = TimeSpan.FromSeconds(1);
}
