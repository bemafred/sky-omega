// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace SkyOmega.Mercury.Abstractions;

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
    public bool Success { get; init; }
    public ExecutionResultKind Kind { get; init; }
    public string[]? Variables { get; init; }
    public List<Dictionary<string, string>>? Rows { get; init; }
    public bool? AskResult { get; init; }
    public List<(string Subject, string Predicate, string Object)>? Triples { get; init; }
    public string? ErrorMessage { get; init; }
    public TimeSpan ParseTime { get; init; }
    public TimeSpan ExecutionTime { get; init; }
}

/// <summary>
/// Result of a SPARQL update execution.
/// </summary>
public sealed class UpdateResult
{
    public bool Success { get; init; }
    public int AffectedCount { get; init; }
    public string? ErrorMessage { get; init; }
    public TimeSpan ParseTime { get; init; }
    public TimeSpan ExecutionTime { get; init; }
}

/// <summary>
/// Result of a store pruning operation.
/// </summary>
public sealed class PruneResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public long QuadsScanned { get; init; }
    public long QuadsWritten { get; init; }
    public long BytesSaved { get; init; }
    public TimeSpan Duration { get; init; }
    public bool DryRun { get; init; }
}

/// <summary>
/// What a store holds, as <c>:stats</c>, <c>mercury_stats</c>, <c>/status</c> and Mercury's page show it (ADR-072).
/// </summary>
public sealed class StoreStatistics
{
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

    public long AtomCount { get; init; }
    public long TotalBytes { get; init; }
    public long WalTxId { get; init; }
    public long WalCheckpoint { get; init; }
    public long WalSize { get; init; }
}
