// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Canyala.Mercury.Abstractions;

/// <summary>
/// The type of result from executing a SPARQL query or command.
/// </summary>
public enum ExecutionResultKind
{
    /// <summary>No result (empty input, comment only).</summary>
    Empty,

    /// <summary>SELECT query with bindings.</summary>
    Select,

    /// <summary>ASK query with boolean result.</summary>
    Ask,

    /// <summary>CONSTRUCT query with triples.</summary>
    Construct,

    /// <summary>DESCRIBE query with triples.</summary>
    Describe,

    /// <summary>SPARQL Update operation.</summary>
    Update,

    /// <summary>PREFIX declaration registered.</summary>
    PrefixRegistered,

    /// <summary>BASE declaration set.</summary>
    BaseSet,

    /// <summary>REPL command executed (e.g., :help, :clear).</summary>
    Command,

    /// <summary>Parse or execution error.</summary>
    Error
}

/// <summary>
/// Result of a SPARQL query execution.
/// </summary>
public sealed class QueryResult
{
    /// <summary>Whether the query ran to its end. When false, <see cref="ErrorMessage"/> says why.</summary>
    public bool Success { get; init; }
    /// <summary>
    /// Which kind of query it was, and so which of the properties below has the answer; <see cref="ExecutionResultKind.Error"/>
    /// when it failed.
    /// </summary>
    public ExecutionResultKind Kind { get; init; }
    /// <summary>
    /// A SELECT's variables, without the question mark: the projected ones first, then the names given with AS. Null for
    /// other queries.
    /// </summary>
    public string[]? Variables { get; init; }
    /// <summary>
    /// A SELECT's rows: each has the terms its variables are bound to, by the variable's name without the question mark.
    /// A variable the row does not bind is not in it. A term is written as SPARQL writes it: <c>&lt;http://example.org/a&gt;</c>,
    /// <c>"Bob"</c>, <c>"2"^^&lt;http://www.w3.org/2001/XMLSchema#integer&gt;</c>. Null for other queries.
    /// </summary>
    public List<Dictionary<string, string>>? Rows { get; init; }
    /// <summary>An ASK's answer. Null for other queries.</summary>
    public bool? AskResult { get; init; }
    /// <summary>The triples of a CONSTRUCT or a DESCRIBE, their terms written as in <see cref="Rows"/>. Null for other queries.</summary>
    public List<(string Subject, string Predicate, string Object)>? Triples { get; init; }
    /// <summary>Why the query failed. Null when it did not.</summary>
    public string? ErrorMessage { get; init; }
    /// <summary>How long the query's text took to parse.</summary>
    public TimeSpan ParseTime { get; init; }
    /// <summary>How long the query ran, to its end or until it failed. Zero when it could not be parsed.</summary>
    public TimeSpan ExecutionTime { get; init; }
}

/// <summary>
/// Result of a SPARQL update execution.
/// </summary>
public sealed class UpdateResult
{
    /// <summary>
    /// Whether every operation of the request was done. When false, <see cref="ErrorMessage"/> says why, and the operations
    /// before the one that failed are done.
    /// </summary>
    public bool Success { get; init; }
    /// <summary>
    /// How many quads the request changed: one added that was there already, or deleted that was not, does not count. LOAD
    /// counts every quad it read.
    /// </summary>
    public int AffectedCount { get; init; }
    /// <summary>Why the update failed. Null when it did not.</summary>
    public string? ErrorMessage { get; init; }
    /// <summary>How long the request's text took to parse.</summary>
    public TimeSpan ParseTime { get; init; }
    /// <summary>How long the request ran, to its end or until it failed. Zero when it could not be parsed.</summary>
    public TimeSpan ExecutionTime { get; init; }
}

/// <summary>
/// Result of a store pruning operation.
/// </summary>
public sealed class PruneResult
{
    /// <summary>Whether the store was pruned. When false, <see cref="ErrorMessage"/> says why.</summary>
    public bool Success { get; init; }
    /// <summary>Why the pruning failed. Null when it did not.</summary>
    public string? ErrorMessage { get; init; }
    /// <summary>How many quads were read from the store.</summary>
    public long QuadsScanned { get; init; }
    /// <summary>How many quads were written to the pruned copy; on a dry run, how many would have been.</summary>
    public long QuadsWritten { get; init; }
    /// <summary>
    /// How many bytes less the pruned copy has of atoms' text and log than the store had. A dry run makes no copy, so it says
    /// nothing there.
    /// </summary>
    public long BytesSaved { get; init; }
    /// <summary>How long the pruning took.</summary>
    public TimeSpan Duration { get; init; }
    /// <summary>Whether the pruning was only tried: a dry run changes nothing.</summary>
    public bool DryRun { get; init; }
}

/// <summary>
/// What a store holds, as <c>:stats</c>, <c>mercury_stats</c>, <c>/status</c> and Mercury's page show it (ADR-072).
/// </summary>
public sealed class StoreStatistics
{
    /// <summary>The store's profile, chosen when it was created.</summary>
    public StoreProfile Profile { get; init; }

    /// <summary>
    /// The quads the store asserts now: what a query for everything returns, in the default graph and the named graphs
    /// together (ADR-072 D1). On a Cognitive store the facts remembered now, on a Graph or Minimal store the facts
    /// asserted now, on a Reference store every quad of the load.
    /// </summary>
    public long QuadCount { get; init; }

    /// <summary>
    /// The entries the store holds (ADR-072 D2), which a delete does not take away: on a Cognitive store every period,
    /// the forgotten ones too; on a Graph or Minimal store every fact, the retracted ones too; on a Reference store
    /// the same number as <see cref="QuadCount"/>. Zero says that nothing was ever written to the store.
    /// </summary>
    public long HeldCount { get; init; }

    /// <summary>The named graphs that hold a quad the store asserts now, in the order of the store's first index.</summary>
    public IReadOnlyList<string> NamedGraphs { get; init; } = [];

    /// <summary>What <see cref="QuadCount"/> counts on this profile, in the profile's own words (ADR-072 Q3).</summary>
    public string QuadsAre => Profile switch
    {
        StoreProfile.Cognitive => "remembered now",
        StoreProfile.Graph or StoreProfile.Minimal => "asserted now",
        _ => "as loaded"
    };

    /// <summary>What <see cref="HeldCount"/> counts on this profile, in the profile's own words (ADR-072 Q3).</summary>
    public string HeldAre => Profile switch
    {
        StoreProfile.Cognitive => "periods, the forgotten ones too",
        StoreProfile.Graph or StoreProfile.Minimal => "facts, the retracted ones too",
        _ => "quads"
    };

    /// <summary>How many atoms the store has: the text of a term is stored once, however many quads it is in.</summary>
    public long AtomCount { get; init; }
    /// <summary>The bytes of the atoms' text and the log. The indexes are not in it.</summary>
    public long TotalBytes { get; init; }
    /// <summary>The number of the last transaction in the log. Zero on a store without a log.</summary>
    public long WalTxId { get; init; }
    /// <summary>The number of the last transaction the indexes are known to hold on disk. Zero on a store without a log.</summary>
    public long WalCheckpoint { get; init; }
    /// <summary>The size of the log, in bytes. Zero on a store without a log.</summary>
    public long WalSize { get; init; }
}
