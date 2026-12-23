namespace SkyOmega.Mercury.Sparql.Types;

/// <summary>
/// A query calls a function Mercury does not have. The text is a query (SPARQL 1.1 §17.6 leaves a function's IRI open, and
/// W3C's syntax-function tests must parse), so it is found when the call would be made, and it ends the query: as an
/// error value it would leave a FILTER with no rows, which reads as "nothing found".
/// </summary>
internal sealed class SparqlFunctionException(ReadOnlySpan<char> name) : Exception($"Unknown function '{name}'");
