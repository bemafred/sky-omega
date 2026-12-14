// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace SkyOmega.Mercury.Runtime.IO;

/// <summary>
/// Well-known ports and pipe names for Mercury instances.
/// </summary>
public static class MercuryPorts
{
    /// <summary>
    /// Default HTTP port for MCP server.
    /// </summary>
    public const int Mcp = 3030;

    /// <summary>
    /// Default HTTP port for CLI instance.
    /// </summary>
    public const int Cli = 3031;

    /// <summary>
    /// Default HTTP port for mercuryd (ADR-065 Q1).
    /// </summary>
    public const int Daemon = 3032;

    /// <summary>
    /// Named pipe for MCP server.
    /// </summary>
    public const string McpPipeName = "mercury-mcp";

    /// <summary>
    /// The attach socket, or pipe, of the store at <paramref name="storePath"/>, whichever process serves it (ADR-068
    /// D3): the name the process that holds the store makes it with, and the name a client connects to. A store is held
    /// by one process at a time, so one name serves mercury-mcp and mercuryd alike.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On Linux and macOS it is the socket <c>mercury.sock</c> in the store's directory, beside <c>mercury.log</c>,
    /// named by its full path, so where it is does not depend on a process's temporary directory. A socket's path is
    /// held in its address with a terminating zero: on Linux in 108 bytes, so a path of 107 bytes is bound and one of
    /// 108 refused (measured on zbook, 2026-11-21), and on macOS in 104. A longer path is refused where the socket is
    /// made, and the refusal names it: there is no other place for the socket (ADR-068 D3).
    /// </para>
    /// <para>On Windows it is the pipe <c>mercury-&lt;store name&gt;</c>.</para>
    /// </remarks>
    public static string StorePipeName(string storePath)
    {
        var store = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storePath));
        return OperatingSystem.IsWindows() ? $"mercury-{Path.GetFileName(store)}" : Path.Combine(store, "mercury.sock");
    }

    /// <summary>
    /// The pipe a target of <c>mercury --attach</c> names: <c>mcp</c> (in any case) is mercury-mcp's pipe, and any other
    /// target is the name of a pipe as it is. The CLI hosts no pipe, so there is no <c>cli</c> target (ADR-065 D7).
    /// </summary>
    public static string AttachPipeName(string target) =>
        string.Equals(target, "mcp", StringComparison.OrdinalIgnoreCase) ? McpPipeName : target;

    /// <summary>
    /// Get the SPARQL endpoint URL for a port, on localhost.
    /// </summary>
    public static string GetEndpoint(int port) => GetEndpoint("localhost", port);

    /// <summary>
    /// Get the SPARQL endpoint URL for a host and a port.
    /// </summary>
    public static string GetEndpoint(string host, int port) => GetBaseUrl(host, port) + "sparql";

    /// <summary>
    /// Get the base URL for a port, on localhost.
    /// </summary>
    public static string GetBaseUrl(int port) => GetBaseUrl("localhost", port);

    /// <summary>
    /// Get the base URL a listener listens on for a host and a port (ADR-065 D4). The host is a name, an IP address,
    /// or <c>+</c> or <c>*</c> for every network; an IPv6 address is put in brackets, as a URL has it.
    /// </summary>
    public static string GetBaseUrl(string host, int port) =>
        host.Contains(':') && !host.StartsWith('[') ? $"http://[{host}]:{port}/" : $"http://{host}:{port}/";
}
