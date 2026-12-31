// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Server;
using SkyOmega.Mercury;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Sparql.Results;
using SkyOmega.Mercury.Storage;

namespace SkyOmega.Mercury.Mcp;

/// <summary>
/// Holds the resolved store path for DI injection.
/// </summary>
public sealed class StorePathHolder(string path)
{
    public string Path { get; } = path;
}

[McpServerToolType]
public sealed class MercuryTools
{
    private readonly QuadStorePool _pool;
    private readonly StorePathHolder _storePath;

    public MercuryTools(QuadStorePool pool, StorePathHolder storePath)
    {
        _pool = pool;
        _storePath = storePath;
    }

    [McpServerTool(Name = "mercury_query"), Description("Execute a SPARQL SELECT, ASK, CONSTRUCT, or DESCRIBE query against the Mercury triple store. Supports text:match(?var, \"term\") in FILTER clauses for case-insensitive full-text search. The store keeps when each fact was memorized and forgotten (Cognitive SPARQL): after a triple pattern, MEMORIZED [?t] [SINCE a] [BEFORE b] binds and selects the memorized time and FORGOTTEN [?t] [SINCE a] [BEFORE b] the forgotten one; INCLUDING FORGOTTEN after the query makes every pattern match forgotten facts too. SELECT returns SPARQL 1.1 TSV (literals escaped: \\\", \\\\, \\n, \\t, \\r); CONSTRUCT and DESCRIBE return N-Triples. Both end with a count line.")]
    public string Query([Description("The SPARQL query to execute")] string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return "Error: Query is required";

        try
        {
            var result = SparqlEngine.Query(_pool.Active, query);
            if (!result.Success)
                return $"Error: {result.ErrorMessage}";

            var sb = new StringBuilder();

            switch (result.Kind)
            {
                case ExecutionResultKind.Select:
                    // SPARQL 1.1 TSV, through the writer the CLI and the HTTP endpoint use: a ?var header, terms in
                    // SPARQL syntax with tab, line feed, CR, quote and backslash escaped. Joining the stored terms by
                    // hand let a line break in a literal start a new row and a tab start a new column.
                    var rows = result.Rows ?? [];
                    using (var writer = new StringWriter(sb))
                    using (var tsv = new SparqlCsvResultWriter(writer, useTsv: true))
                    {
                        tsv.WriteHead(result.Variables ?? []);
                        foreach (var row in rows)
                            tsv.WriteResult(row);
                        tsv.WriteEnd();
                    }
                    sb.AppendLine($"\n{rows.Count} result(s)");
                    break;

                case ExecutionResultKind.Ask:
                    sb.AppendLine(result.AskResult == true ? "true" : "false");
                    break;

                case ExecutionResultKind.Construct:
                case ExecutionResultKind.Describe:
                    // Through Mercury's N-Triples writer, which escapes the literals. Joining the stored terms by hand
                    // left quotes, backslashes and line breaks unescaped, so the output did not parse back.
                    var triples = result.Triples ?? [];
                    using (var writer = new StringWriter(sb))
                        RdfEngine.WriteTriples(writer, RdfFormat.NTriples, triples);
                    sb.AppendLine($"\n{triples.Count} triple(s)");
                    break;

                default:
                    return "Error: Unsupported query type";
            }

            return sb.ToString().Trim();
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }

    [McpServerTool(Name = "mercury_update"), Description("Execute a SPARQL UPDATE (INSERT, DELETE, LOAD, CLEAR, etc.) to modify the triple store. INSERT memorizes and DELETE forgets; the store records when, so a write needs no timestamp of its own, and a forgotten fact stays queryable with FORGOTTEN.")]
    public string Update([Description("The SPARQL UPDATE statement to execute")] string update)
    {
        if (string.IsNullOrWhiteSpace(update))
            return "Error: Update statement is required";

        try
        {
            var result = SparqlEngine.Update(_pool.Active, update);
            if (!result.Success)
                return $"Error: {result.ErrorMessage}";

            return $"OK - {result.AffectedCount} triple(s) affected";
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }

    [McpServerTool(Name = "mercury_stats"), Description("Get Mercury store statistics: the storage profile, the quads a query returns now, the entries the store holds beside them (forgotten or retracted ones too), atoms, storage size and WAL status")]
    public string Stats()
    {
        var stats = SparqlEngine.GetStatistics(_pool.Active);

        var sb = new StringBuilder();
        sb.AppendLine("Mercury Store Statistics:");
        sb.AppendLine($"  Profile: {stats.Profile}");
        sb.AppendLine($"  Quads: {stats.QuadCount:N0} {stats.QuadsAre}");
        sb.AppendLine($"  Held: {stats.HeldCount:N0} {stats.HeldAre}");
        sb.AppendLine($"  Atoms: {stats.AtomCount:N0}");
        sb.AppendLine($"  Storage: {ByteFormatter.FormatCompact(stats.TotalBytes)}");
        sb.AppendLine($"  WAL TxId: {stats.WalTxId:N0}");
        sb.AppendLine($"  WAL Checkpoint: {stats.WalCheckpoint:N0}");
        sb.AppendLine($"  WAL Size: {ByteFormatter.FormatCompact(stats.WalSize)}");

        return sb.ToString().Trim();
    }

    [McpServerTool(Name = "mercury_graphs"), Description("List all named graphs in the Mercury triple store")]
    public string Graphs()
    {
        var graphs = SparqlEngine.GetNamedGraphs(_pool.Active);

        if (graphs.Count == 0)
            return "No named graphs. Only the default graph exists.";

        var sb = new StringBuilder();
        sb.AppendLine($"Named graphs ({graphs.Count}):");
        foreach (var g in graphs.OrderBy(g => g))
        {
            if (g.StartsWith('<') && g.EndsWith('>'))
                sb.AppendLine($"  {g}");
            else
                sb.AppendLine($"  <{g}>");
        }

        return sb.ToString().Trim();
    }

    [McpServerTool(Name = "mercury_store"), Description("Get the filesystem path of the Mercury store folder")]
    public string Store()
    {
        return _storePath.Path;
    }

    [McpServerTool(Name = "mercury_version"), Description("Get the Mercury MCP server version")]
    public string Version() => ToolVersion.Line("mercury-mcp", typeof(MercuryTools).Assembly);

    // Pruning is intentionally NOT exposed through MCP. Per ADR-006 (MCP Surface Discipline),
    // destructive operations whose effects an AI shouldn't initiate autonomously are CLI-only.
    // To prune a Mercury store, a person stops mercury-mcp, opens the store with `mercury --store mcp`
    // and runs `:prune` in the REPL.
    //
    // For Reference profile stores, see also ADR-007 (Sealed Substrate Immutability):
    // pruning a Reference store is rejected at plan time; the alternative is to bulk-load
    // the source data with the desired filters into a new Reference store.
}
