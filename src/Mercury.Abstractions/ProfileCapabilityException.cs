namespace Canyala.Mercury.Abstractions;

/// <summary>
/// Thrown when a caller requests an operation that the store's <see cref="StoreSchema"/>
/// does not support. Typical causes (per ADR-029):
/// <list type="bullet">
/// <item>A session-API mutation (Add, Delete, SPARQL UPDATE) against a Reference-profile
/// store — Decision 7 makes Reference session-API immutable.</item>
/// <item>A temporal query (AS_OF, history, range) against a non-temporal profile.</item>
/// </list>
/// </summary>
public sealed class ProfileCapabilityException : System.InvalidOperationException
{
    /// <summary>An operation the store's profile does not have, as <paramref name="message"/> says.</summary>
    public ProfileCapabilityException(string message) : base(message) { }
    /// <summary>An operation the store's profile does not have, with the exception that led to it.</summary>
    public ProfileCapabilityException(string message, System.Exception inner) : base(message, inner) { }
}
