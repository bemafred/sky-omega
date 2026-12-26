using System.Globalization;

namespace SkyOmega.DrHook.Engine;

/// <summary>How a value read at a stop is written, the same in a tool's reply, a log message and a view.</summary>
public static class ValueText
{
    /// <summary><paramref name="value"/> in the invariant culture, dates as ISO 8601, and with the member's name when it is an enum's
    /// number: <c>Friday (5)</c>.</summary>
    public static string Of(object value, string? enumMember = null) => value switch
    {
        _ when enumMember is not null => $"{enumMember} ({Of(value)})",
        // The time zone is the target's, so a local time's offset is not known here.
        DateTime d => d.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + d.Kind switch { DateTimeKind.Utc => "Z", DateTimeKind.Local => " (local)", _ => "" },
        DateTimeOffset d => d.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };
}
