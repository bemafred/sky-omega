// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkyOmega.Mercury.Serving;

namespace SkyOmega.Mercury.Hosting;

/// <summary>Where a store host serves its store.</summary>
public sealed class StoreEndpointOptions
{
    /// <summary>The hosts the HTTP endpoint listens on (<see cref="StoreArguments.Hosts"/>).</summary>
    public required IReadOnlyList<string> Hosts { get; init; }

    /// <summary>The HTTP endpoint's port; 0 for a port the system chooses at the start.</summary>
    public required int Port { get; init; }

    /// <summary>The names the HTTP endpoint answers to beside its hosts (<see cref="StoreArguments.Names"/>).</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Whether what stands in front of the endpoint passed a request on, told by the request's headers
    /// (<see cref="IisModule.PassedOn"/>); a request it did not pass on is refused. Null, and nothing is asked.</summary>
    public Func<Func<string, string?>, bool>? PassedOn { get; init; }

    /// <summary>The certificate the HTTP endpoint serves HTTPS with (<see cref="StoreArguments.ReadCertificate"/>);
    /// null, and it serves HTTP.</summary>
    public EndpointCertificate? Certificate { get; init; }

    /// <summary>Whether the HTTP endpoint takes updates (<c>POST /sparql/update</c>).</summary>
    public bool EnableUpdates { get; init; }

    /// <summary>The attach pipe's name; null when the store is served with no attach pipe (ADR-068 D3).</summary>
    public required string? PipeName { get; init; }

    /// <summary>The tool's option that serves the store with no attach pipe, which a pipe that cannot be made is said
    /// with; null when the tool has none.</summary>
    public string? NoPipeOption { get; init; }

    /// <summary>What a client of the attach pipe is told when it connects.</summary>
    public required string PipeWelcome { get; init; }

    /// <summary>The attach pipe's REPL prompt.</summary>
    public required string PipePrompt { get; init; }
}

/// <summary>
/// A process that holds one store and serves it until it is stopped, on the .NET Generic Host: mercury-mcp, and
/// mercuryd (ADR-065 D11).
/// </summary>
public static class StoreHost
{
    /// <summary>
    /// A host builder for <paramref name="store"/>: no configuration, since a tool's options are its arguments; the
    /// host's own log lines on standard error; and the store and its pool as services. A tool adds its own services,
    /// then the endpoints (<see cref="AddStoreEndpoints"/>).
    /// </summary>
    /// <remarks>
    /// The host's defaults read appsettings.json from the working directory and watch that directory, and every one
    /// below it, for a change of the file. A service's working directory is / under systemd: on elite, 2026-11-30,
    /// mercuryd held 65,118 of its user's 65,536 inotify watches, and listened 80 s after its store was open.
    /// </remarks>
    public static HostApplicationBuilder CreateBuilder(StoreSession store)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        // Standard output may be a protocol (MCP's), so every log line goes to standard error.
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(store.Pool);
        return builder;
    }

    /// <summary>The store's HTTP endpoint and its attach pipe, when it has one, each started and stopped with the
    /// host.</summary>
    public static HostApplicationBuilder AddStoreEndpoints(this HostApplicationBuilder builder, StoreEndpointOptions options)
    {
        builder.Services.AddSingleton(sp =>
            new HttpServerHostedService(sp.GetRequiredService<StoreSession>(), options.Hosts, options.Port, options.EnableUpdates,
                options.Names, options.PassedOn, options.Certificate));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<HttpServerHostedService>());
        if (options.PipeName is not { } pipeName)
            return builder;
        builder.Services.AddSingleton(sp =>
            new PipeServerHostedService(sp.GetRequiredService<StoreSession>(), pipeName, options.PipeWelcome,
                options.PipePrompt, options.NoPipeOption));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<PipeServerHostedService>());
        return builder;
    }

    /// <summary>
    /// Runs <paramref name="host"/> until it is stopped, by SIGTERM, SIGINT or the host itself, then closes
    /// <paramref name="store"/>. The stop signals stay handled until the store is closed (<see cref="StopSignals"/>).
    /// </summary>
    /// <remarks>
    /// A host that fails, most often at its start (an address it cannot listen on, a pipe it cannot make), is said on
    /// standard error and in the store's log, and the store is closed all the same (ADR-065 D3). The endpoints have
    /// stopped by then: the host disposes them, and the HTTP endpoint's disposal lets its responses in progress finish
    /// (the pipe starts last, so a failed start leaves it no session).
    /// </remarks>
    /// <param name="host">The host, which this disposes.</param>
    /// <param name="store">The store, closed once the host has stopped.</param>
    /// <param name="closing">Called after the host has stopped and before the store is closed.</param>
    /// <returns>The process's exit code: 0 when the host stopped, 1 when it failed.</returns>
    public static async Task<int> RunAsync(IHost host, StoreSession store, Action? closing = null)
    {
        using var signals = StopSignals.Register();
        int exitCode = 0;
        try
        {
            await host.RunAsync(signals.Token);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            store.Log?.Log(Diagnostics.LogLevel.Error, $"The store cannot be served: {ex}");
            exitCode = 1;
        }
        closing?.Invoke();
        store.Dispose();
        return exitCode;
    }
}
