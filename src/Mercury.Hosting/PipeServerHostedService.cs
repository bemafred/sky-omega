// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using SkyOmega.Mercury.Diagnostics;
using SkyOmega.Mercury.Runtime.IO;
using SkyOmega.Mercury.Serving;

namespace SkyOmega.Mercury.Hosting;

/// <summary>The store's attach pipe, started and stopped with the host: each client that connects gets a REPL
/// session of its own over the store (<see cref="ReplSessions"/>).</summary>
public sealed class PipeServerHostedService : IHostedService, IDisposable
{
    private readonly StoreSession _store;
    private readonly PipeServer _pipeServer;
    private readonly string? _noPipeOption;

    /// <summary>The pipe <paramref name="pipeName"/> over <paramref name="store"/>.</summary>
    /// <param name="store">The store each session queries and updates.</param>
    /// <param name="pipeName">The pipe's name.</param>
    /// <param name="welcomeMessage">What a client is told when it connects.</param>
    /// <param name="prompt">The REPL's prompt.</param>
    /// <param name="noPipeOption">The tool's option that serves the store with no attach pipe; null when it has
    /// none.</param>
    public PipeServerHostedService(StoreSession store, string pipeName, string welcomeMessage, string prompt,
        string? noPipeOption)
    {
        _store = store;
        _noPipeOption = noPipeOption;
        _pipeServer = new PipeServer(pipeName, () => ReplSessions.Create(store), welcomeMessage, prompt);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The pipe cannot be made (<see cref="PipeServer.Start"/>): the message
    /// names it.</exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _pipeServer.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException or SocketException)
        {
            // A SocketException is the system's refusal of the socket itself on Linux and macOS, as a sandbox's: its
            // message names nothing ("Address family not supported by protocol", measured on zbook, 2026-12-21).
            throw new InvalidOperationException(
                $"The attach pipe {_pipeServer.PipeName} cannot be made: {ex.Message}" +
                (_noPipeOption is null ? "" : $"{Environment.NewLine}With {_noPipeOption} the store is served without it."), ex);
        }
        Console.Error.WriteLine($"  Pipe: {_pipeServer.PipeName}");
        _store.Log?.Log(LogLevel.Info, $"Serving the attach pipe at {_pipeServer.PipeName}");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>Returns once each session's command in progress has run (<see cref="PipeServer.StopAsync"/>), whatever
    /// the host's token: the store is closed after the host has stopped.</remarks>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _pipeServer.StopAsync();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _pipeServer.Dispose();
    }
}
