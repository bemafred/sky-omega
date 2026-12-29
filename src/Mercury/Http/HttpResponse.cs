// HttpResponse.cs
// The status and headers of the response to one HTTP request.
// No external dependencies, only BCL
// .NET 10 / C# 14

using System.Globalization;
using System.Text;

namespace SkyOmega.Mercury.Http;

/// <summary>
/// The status and headers of the response to one request. The server's respond function sets them and returns the
/// body; <see cref="HttpServer"/> writes the response, and says its length and what becomes of its connection itself.
/// </summary>
internal sealed class HttpResponse
{
    public int StatusCode { get; set; } = 200;

    /// <summary>
    /// The words after the status code. When null, the code's own words (<see cref="ReasonOf"/>).
    /// </summary>
    public string? StatusDescription { get; set; }

    public string? ContentType { get; set; }

    /// <summary>
    /// The headers beside Content-Type. Content-Length, Transfer-Encoding and Connection are the server's to say: a
    /// response that carries one of them is not sent, and its request is answered 500.
    /// </summary>
    public HttpHeaders Headers { get; } = new();

    /// <summary>
    /// Makes this the response that says what went wrong: sets the status, and returns a JSON body with the status
    /// description and the message.
    /// </summary>
    public byte[] Error(int statusCode, string statusDescription, string message)
    {
        StatusCode = statusCode;
        StatusDescription = statusDescription;
        ContentType = "application/json";

        var body = new StringBuilder("{\"error\":\"");
        AppendJson(body, statusDescription);
        body.Append("\",\"message\":\"");
        AppendJson(body, message);
        body.Append("\"}");
        return Encoding.UTF8.GetBytes(body.ToString());
    }

    private static void AppendJson(StringBuilder json, string text)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': json.Append("\\\\"); break;
                case '"': json.Append("\\\""); break;
                case '\n': json.Append("\\n"); break;
                case '\r': json.Append("\\r"); break;
                case '\t': json.Append("\\t"); break;
                case < ' ': json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                default: json.Append(c); break;
            }
        }
    }

    /// <summary>
    /// The words of a status code (RFC 9110 15), for the codes Mercury's servers answer with.
    /// </summary>
    public static string ReasonOf(int statusCode) => statusCode switch
    {
        200 => "OK",
        201 => "Created",
        204 => "No Content",
        205 => "Reset Content",
        304 => "Not Modified",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        406 => "Not Acceptable",
        408 => "Request Timeout",
        409 => "Conflict",
        412 => "Precondition Failed",
        413 => "Content Too Large",
        415 => "Unsupported Media Type",
        417 => "Expectation Failed",
        428 => "Precondition Required",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        501 => "Not Implemented",
        503 => "Service Unavailable",
        505 => "HTTP Version Not Supported",
        _ => "Status " + statusCode.ToString(CultureInfo.InvariantCulture),
    };
}
