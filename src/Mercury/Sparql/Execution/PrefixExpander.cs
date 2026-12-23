using SkyOmega.Mercury.Sparql.Execution.Operators;
using SkyOmega.Mercury.Sparql.Patterns;
using SkyOmega.Mercury.Sparql.Types;

namespace SkyOmega.Mercury.Sparql.Execution;

/// <summary>
/// The single SPARQL prefixed-name expander. Resolves <c>prefix:local</c> to a full IRI against the
/// query's <see cref="PrefixMapping"/> set, and — per W3C SPARQL 1.1 §4.1.3 — raises a
/// <see cref="SparqlParseException"/> for an <b>undefined</b> prefix rather than silently returning the
/// unexpanded token (which then matched no atom and produced an empty, silently-wrong result). Full IRIs
/// (<c>&lt;…&gt;</c>), literals (<c>"…"</c>), blank nodes (<c>_:…</c>), bare tokens with no colon, and the
/// <c>a</c> keyword pass through untouched.
///
/// <para>Was duplicated across five executors (QueryExecutor, ConstructResults, QueryResults.Patterns,
/// UpdateExecutor, TriplePatternScan), each with the same silent <c>return term</c> on a prefix miss.</para>
///
/// <para>Zero-GC on the pass-through and lookup; one string allocation per genuine expansion (the built
/// IRI), held by the caller's <paramref name="scratch"/> field so the returned span stays valid.</para>
/// </summary>
internal static class PrefixExpander
{
    /// <summary>Resolve a prefixed name to its full IRI string, or <c>null</c> when <paramref name="term"/>
    /// is not a prefixed name needing expansion (full IRI / literal / blank node / bare token — the caller
    /// passes those through unchanged). Returns rdf:type for the <c>a</c> keyword. THROWS for an undefined
    /// prefix. The returned string is the caller's to hold (assign to its scratch field) so a span over it
    /// stays valid — returning the string rather than a <c>ref</c>-span keeps the ref-struct callers legal.</summary>
    public static string? TryExpand(ReadOnlySpan<char> term, PrefixMapping[]? prefixes, ReadOnlySpan<char> source)
    {
        // Full IRI / literal / blank node / empty — not a prefixed name (caller passes through).
        if (term.Length == 0 || term[0] == '<' || term[0] == '"' || term[0] == '_')
            return null;

        // 'a' keyword — shorthand for rdf:type.
        if (term.Length == 1 && term[0] == 'a')
            return SyntheticTerms.RdfType;

        int colonIdx = term.IndexOf(':');
        if (colonIdx < 0)
            return null; // a bare token with no colon is not a prefixed name (caller passes through)

        ReadOnlySpan<char> iri = NamespaceOf(term, colonIdx, prefixes, source);
        ReadOnlySpan<char> localPart = term.Slice(colonIdx + 1);
        if (localPart.IndexOf('\\') < 0)
            return string.Concat("<".AsSpan(), iri, localPart, ">".AsSpan());
        // [173] PN_LOCAL_ESC: the IRI holds the escaped character, not the '\' (:a\-b is <…a-b>); a
        // [171] PERCENT stays as written
        var built = new System.Text.StringBuilder(iri.Length + localPart.Length + 2);
        built.Append('<').Append(iri);
        for (int i = 0; i < localPart.Length; i++)
        {
            if (localPart[i] == '\\' && i + 1 < localPart.Length)
                i++;
            built.Append(localPart[i]);
        }
        return built.Append('>').ToString();
    }

    /// <summary>The IRI the prefix of the prefixed name <paramref name="term"/>, its colon at <paramref name="colon"/>,
    /// is declared as, without its brackets. THROWS for an undefined prefix: a static error per W3C SPARQL 1.1 §4.1.3,
    /// not an empty match.</summary>
    public static ReadOnlySpan<char> NamespaceOf(ReadOnlySpan<char> term, int colon, PrefixMapping[]? prefixes, ReadOnlySpan<char> source)
    {
        ReadOnlySpan<char> prefixWithColon = term.Slice(0, colon + 1); // stored prefixes include the trailing ':'
        foreach (PrefixMapping m in prefixes ?? [])
        {
            if (!prefixWithColon.SequenceEqual(source.Slice(m.PrefixStart, m.PrefixLength)))
                continue;
            ReadOnlySpan<char> iri = source.Slice(m.IriStart, m.IriLength); // bracketed: "<http://example.org/>"
            return iri.Length >= 2 && iri[0] == '<' && iri[^1] == '>' ? iri.Slice(1, iri.Length - 2) : iri;
        }
        throw new SparqlParseException($"Undefined prefix '{prefixWithColon.ToString()}' in '{term.ToString()}'");
    }

    /// <summary>Build the <see cref="PrefixMapping"/> set from a parsed <see cref="Prologue"/> — the form
    /// the executors that hold only a prologue pass to <see cref="Expand"/>. Null when no prefixes.</summary>
    public static PrefixMapping[]? Extract(in Prologue prologue)
    {
        if (prologue.PrefixCount == 0)
            return null;
        var mappings = new PrefixMapping[prologue.PrefixCount];
        for (int i = 0; i < prologue.PrefixCount; i++)
        {
            var (ps, pl, irs, irl) = prologue.GetPrefix(i);
            mappings[i] = new PrefixMapping { PrefixStart = ps, PrefixLength = pl, IriStart = irs, IriLength = irl };
        }
        return mappings;
    }
}
