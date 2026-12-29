// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using SkyOmega.Mercury.Http;

namespace SkyOmega.Mercury.Tests.Sparql;

/// <summary>
/// A SPARQL endpoint of a test's own, which answers each query with one row, <c>?gate</c> bound to "opened", only once
/// the test opens it. It says when it is first asked, so a test can act while a query waits on it.
/// </summary>
/// <remarks>
/// Disposing it opens it and waits for every answer it began, so that none is still being written when the test ends.
/// An answer to a query whose HTTP client has given up (100 s) is not written, so the wait is bounded by that.
/// </remarks>
internal sealed class GatedSparqlEndpoint : IDisposable
{
    private readonly HttpServer _server;
    private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public GatedSparqlEndpoint()
    {
        _server = new HttpServer(["http://localhost:0/"], AnswerWhenOpenedAsync);
        _server.Start();
        Url = $"{_server.BaseUris[0]}sparql";
    }

    /// <summary>The endpoint's address, for a SERVICE clause.</summary>
    public string Url { get; }

    /// <summary>Completes when the endpoint is first asked.</summary>
    public Task Asked => _asked.Task;

    /// <summary>Lets the endpoint answer the queries waiting on it and every one after.</summary>
    public void Open() => _opened.TrySetResult();

    public void Dispose()
    {
        Open();
        try
        {
            _server.StopAsync().Wait(TimeSpan.FromSeconds(150));
        }
        finally
        {
            _server.Dispose();
        }
    }

    private async Task<byte[]> AnswerWhenOpenedAsync(HttpRequest request, HttpResponse response, CancellationToken token)
    {
        _asked.TrySetResult();
        await _opened.Task;
        response.ContentType = "application/sparql-results+json";
        return Encoding.UTF8.GetBytes(
            """{"head":{"vars":["gate"]},"results":{"bindings":[{"gate":{"type":"literal","value":"opened"}}]}}""");
    }
}
