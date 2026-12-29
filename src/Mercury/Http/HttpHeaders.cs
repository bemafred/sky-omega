// HttpHeaders.cs
// The header fields of an HTTP request or response.
// No external dependencies, only BCL
// .NET 10 / C# 14

namespace SkyOmega.Mercury.Http;

/// <summary>
/// The header fields of a request or a response, in the order they were given. A name may be given more than once.
/// </summary>
internal sealed class HttpHeaders
{
    private readonly List<KeyValuePair<string, string>> _fields = [];

    /// <summary>
    /// The fields, in the order they were given.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> Fields => _fields;

    /// <summary>
    /// The value of the field with this name, in any letter case: null when it was not given, and the values joined
    /// with ", " when it was given more than once (RFC 9110 5.3).
    /// </summary>
    public string? this[string name]
    {
        get
        {
            string? value = null;
            foreach (var field in _fields)
                if (field.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
                    value = value is null ? field.Value : value + ", " + field.Value;
            return value;
        }
    }

    /// <summary>
    /// How many times the field with this name was given.
    /// </summary>
    public int Count(string name)
    {
        var count = 0;
        foreach (var field in _fields)
            if (field.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
                count++;
        return count;
    }

    /// <summary>
    /// Adds a field.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not a header's name, or the value has a character a header
    /// cannot carry: a line end in a value would begin another header, or another response.</exception>
    public void Add(string name, string value)
    {
        if (!IsName(name))
            throw new ArgumentException($"'{name}' is not a header's name.", nameof(name));
        if (!IsValue(value))
            throw new ArgumentException($"The value of the header {name} has a character a header cannot carry.",
                nameof(value));
        _fields.Add(new KeyValuePair<string, string>(name, value));
    }

    /// <summary>
    /// Whether the text is a header's name, and a method's: a token (RFC 9110 5.6.2).
    /// </summary>
    public static bool IsName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty)
            return false;
        foreach (var c in name)
            if (!char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c))
                return false;
        return true;
    }

    /// <summary>
    /// Whether the text can be a header's value: visible characters, spaces and tabs, and the bytes above ASCII that
    /// older senders use (RFC 9110 5.5). No control character, so no line end.
    /// </summary>
    public static bool IsValue(ReadOnlySpan<char> value)
    {
        foreach (var c in value)
            if (c is not ('\t' or (>= ' ' and <= '~') or (>= '\u0080' and <= '\u00FF')))
                return false;
        return true;
    }
}
