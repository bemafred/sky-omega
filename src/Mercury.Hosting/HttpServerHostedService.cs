// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Extensions.Hosting;
using SkyOmega.Mercury.Diagnostics;
using SkyOmega.Mercury.Runtime.IO;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Sparql.Protocol;

namespace SkyOmega.Mercury.Hosting;

/// <summary>The store's SPARQL endpoint, started and stopped with the host.</summary>
public sealed class HttpServerHostedService : IHostedService, IDisposable, IAsyncDisposable
{
    private readonly StoreSession _store;
    private readonly SparqlHttpServer _httpServer;
    private readonly IReadOnlyList<string> _endpoints;
    private readonly EndpointCertificate? _certificate;

    /// <summary>The endpoint over <paramref name="store"/> at <c>http://{host}:{port}/</c> for each host, which
    /// answers to its hosts and to each of <paramref name="names"/> beside them, and with
    /// <paramref name="passedOn"/> only a request that what stands in front passed on. With
    /// <paramref name="certificate"/> it is at <c>https://{host}:{port}/</c>, and serves HTTPS alone.</summary>
    public HttpServerHostedService(StoreSession store, IReadOnlyList<string> hosts, int port, bool enableUpdates,
        IReadOnlyList<string>? names = null, Func<Func<string, string?>, bool>? passedOn = null,
        EndpointCertificate? certificate = null)
    {
        _store = store;
        _certificate = certificate;
        _httpServer = store.CreateHttpServer(hosts, port, enableUpdates, names, passedOn, certificate);
        _endpoints = [.. hosts.Select(host => MercuryPorts.GetEndpoint(host, port, https: certificate is not null))];
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The endpoint cannot listen on one of its addresses: one that is
    /// not the machine's, a name that is not known, or a port in use.</exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _httpServer.Start();
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                $"The HTTP endpoint cannot listen on {string.Join(", ", _endpoints)}: {ex.Message}", ex);
        }
        // The endpoint's own words for its addresses: with port 0 they say the port the system chose.
        foreach (var address in _httpServer.BaseUris)
        {
            Console.Error.WriteLine($"  HTTP: {address}sparql");
            _store.Log?.Log(LogLevel.Info, $"Serving SPARQL at {address}sparql");
        }
        if (_certificate is not null)
        {
            // What the certificate is for stands beside what the endpoint is reached at: Mercury does not compare them
            Console.Error.WriteLine($"  Certificate: {_certificate}");
            if (_certificate.WhyClientsRefuseIt(DateTime.UtcNow) is { } outOfDate)
                Console.Error.WriteLine($"  Warning: {outOfDate}");
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>Returns once the responses in progress are written (<see cref="SparqlHttpServer.StopAsync"/>), whatever
    /// the host's token: the store is closed after the host has stopped.</remarks>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _httpServer.StopAsync();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _httpServer.Dispose();
    }

    /// <summary>
    /// Stops the endpoint as <see cref="StopAsync"/> does, then disposes it. The host disposes its services so, after a
    /// start that failed once this endpoint had started.
    /// </summary>
    public ValueTask DisposeAsync() => _httpServer.DisposeAsync();
}
