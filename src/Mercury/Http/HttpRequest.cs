// HttpRequest.cs
// One HTTP request, as HttpServer read it.
// No external dependencies, only BCL
// .NET 10 / C# 14

using System.Text;

namespace SkyOmega.Mercury.Http;

/// <summary>
/// One request, read whole by <see cref="HttpServer"/> before the server's respond function sees it.
/// </summary>
internal sealed class HttpRequest
{
    public HttpRequest(string httpMethod, Uri url, HttpHeaders headers, Stream inputStream)
    {
        HttpMethod = httpMethod;
        Url = url;
        Headers = headers;
        InputStream = inputStream;
    }

    /// <summary>
    /// The method, as the client wrote it: methods are case-sensitive (RFC 9110 9.1).
    /// </summary>
    public string HttpMethod { get; }

    /// <summary>
    /// The address the request names: the name and port of its Host, and its target.
    /// </summary>
    public Uri Url { get; }

    public HttpHeaders Headers { get; }

    /// <summary>
    /// The body, already read from the connection, from its start. Empty when the request has none.
    /// </summary>
    public Stream InputStream { get; }

    public string? ContentType => Headers["Content-Type"];

    /// <summary>
    /// The encoding the Content-Type names in its charset, and UTF-8 when it names none or one that is not known.
    /// </summary>
    public Encoding ContentEncoding
    {
        get
        {
            foreach (var parameter in (ContentType ?? "").Split(';'))
            {
                var trimmed = parameter.Trim();
                if (!trimmed.StartsWith("charset=", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    return Encoding.GetEncoding(trimmed["charset=".Length..].Trim('"'));
                }
                catch (Exception notKnown) when (notKnown is ArgumentException or NotSupportedException)
                {
                    // A name that is no encoding's, or UTF-7, which .NET no longer reads
                    return Encoding.UTF8;
                }
            }
            return Encoding.UTF8;
        }
    }

    /// <summary>
    /// The value of the first parameter with this name in the address's query, decoded: a plus is a space, and a
    /// percent sign with two hex digits is a byte of UTF-8. Null when the query has no such parameter.
    /// </summary>
    public string? QueryParameter(string name)
    {
        foreach (var parameter in Url.Query.TrimStart('?').Split('&'))
        {
            var equals = parameter.IndexOf('=');
            var itsName = equals < 0 ? parameter : parameter[..equals];
            if (Uri.UnescapeDataString(itsName.Replace('+', ' ')) == name)
                return equals < 0 ? "" : Uri.UnescapeDataString(parameter[(equals + 1)..].Replace('+', ' '));
        }
        return null;
    }
}
