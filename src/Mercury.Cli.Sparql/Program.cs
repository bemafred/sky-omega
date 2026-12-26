// Program.cs
// Mercury SPARQL CLI - Thin shim that delegates to SparqlTool library

using System;
using System.Threading.Tasks;
using SkyOmega.Mercury;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Sparql.Tool;
using SkyOmega.Mercury.Storage;

namespace SkyOmega.Mercury.Cli.Sparql;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var options = ParseArgs(args);

        if (options.ShowVersion)
        {
            Console.WriteLine(ToolVersion.Line("mercury-sparql", typeof(Program).Assembly));
            return 0;
        }

        if (options.ShowHelp)
        {
            PrintHelp();
            return 0;
        }

        if (options.Error != null)
        {
            Console.Error.WriteLine($"Error: {options.Error}");
            Console.Error.WriteLine("Use --help for usage information.");
            return 1;
        }

        // A store given by its name is made only when that is asked for: a name mistyped would be a new, empty store.
        if (options.Store is { Path: null, Name: { } name } && !options.Create &&
            options.Store.ResolvePath() is { } path && !QuadStorePool.Exists(path) &&
            !NewStore.IsWanted(name, path, StoreProfile.Cognitive, Console.IsInputRedirected ? null : Console.In,
                Console.Error))
            return 1;

        var result = await SparqlTool.RunAsync(options.ToToolOptions(), Console.Out, Console.Error);
        return result.ExitCode;
    }

    private static CliOptions ParseArgs(string[] args)
    {
        var options = new CliOptions();

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            switch (arg)
            {
                case "-v":
                case "--version":
                    options.ShowVersion = true;
                    return options;

                case "-h":
                case "--help":
                    options.ShowHelp = true;
                    return options;

                case "-l":
                case "--load":
                    if (i + 1 >= args.Length) { options.Error = "--load requires a file path"; return options; }
                    options.LoadFile = args[++i];
                    break;

                case "-q":
                case "--query":
                    if (i + 1 >= args.Length) { options.Error = "--query requires a SPARQL query string"; return options; }
                    options.Query = args[++i];
                    break;

                case "-f":
                case "--query-file":
                    if (i + 1 >= args.Length) { options.Error = "--query-file requires a file path"; return options; }
                    options.QueryFile = args[++i];
                    break;

                case "-d":
                case "--data":
                case "--store":
                    if (i + 1 >= args.Length) { options.Error = arg == "--store" ? "--store requires a store's name" : $"{arg} requires a directory path"; return options; }
                    if (options.Store.Read(args, ref i) == ArgumentRead.Refused) { options.Error = options.Store.Error; return options; }
                    break;

                case "--create":
                    options.Create = true;
                    break;

                case "--format":
                    if (i + 1 >= args.Length) { options.Error = "--format requires a format (json, csv, tsv, xml)"; return options; }
                    var format = args[++i].ToLowerInvariant();
                    options.Format = format switch
                    {
                        "json" => OutputFormat.Json,
                        "csv" => OutputFormat.Csv,
                        "tsv" => OutputFormat.Tsv,
                        "xml" => OutputFormat.Xml,
                        _ => OutputFormat.Unknown
                    };
                    if (options.Format == OutputFormat.Unknown) { options.Error = $"Unknown format: {format}. Use json, csv, tsv, or xml."; return options; }
                    break;

                case "--rdf-format":
                    if (i + 1 >= args.Length) { options.Error = "--rdf-format requires a format (nt, nq, ttl, trig, rdf, jsonld)"; return options; }
                    var rdfFormat = args[++i];
                    options.RdfOutputFormat = RdfEngine.DetermineFormatFromExtension(rdfFormat.AsSpan());
                    if (options.RdfOutputFormat == RdfFormat.Unknown) { options.Error = $"Unknown RDF format: {rdfFormat}. Use nt, nq, ttl, trig, rdf or jsonld."; return options; }
                    break;

                case "-e":
                case "--explain":
                    if (i + 1 >= args.Length) { options.Error = "--explain requires a SPARQL query string"; return options; }
                    options.Explain = args[++i];
                    break;

                case "-r":
                case "--repl":
                    options.Repl = true;
                    break;

                default:
                    if (arg.StartsWith("-")) { options.Error = $"Unknown option: {arg}"; return options; }
                    if (options.Query != null || options.QueryFile != null) { options.Error = $"Unexpected argument '{arg}'. Query already set."; return options; }
                    options.Query = arg;
                    break;
            }
        }

        return options;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Mercury SPARQL CLI - Load RDF data and execute SPARQL queries

            USAGE:
                mercury-sparql [OPTIONS] [QUERY]

            OPTIONS:
                -v, --version           Show version information
                -h, --help              Show this help message
                -l, --load <FILE>       Load RDF file (Turtle, N-Triples, RDF/XML, N-Quads, TriG, JSON-LD)
                -q, --query <SPARQL>    Execute SPARQL query
                -f, --query-file <FILE> Execute SPARQL query from file
                --store <NAME>          Use the persistent store of that name, the one mercury --store <NAME> uses.
                                        Asks before it makes one that does not exist
                --create                Make the store --store names, if it does not exist, without asking
                -d, --data <PATH>       Use the persistent store at path (made if it does not exist)
                -e, --explain <SPARQL>  Show query execution plan
                -r, --repl              Start interactive REPL mode
                --format <FORMAT>       Output format for SELECT: json (default), csv, tsv, xml
                --rdf-format <FORMAT>   Output format for CONSTRUCT: nt (default), nq, ttl, trig, rdf, jsonld

            EXAMPLES:
                # Load data and run query (temp store, auto-deleted)
                mercury-sparql --load data.ttl --query "SELECT * WHERE { ?s ?p ?o } LIMIT 10"

                # Load into a persistent store
                mercury-sparql -d ./mydb --load data.ttl

                # Query a store by its name
                mercury-sparql --store shared --query "SELECT ?name WHERE { ?s <http://xmlns.com/foaf/0.1/name> ?name }"

                # Output in CSV format
                mercury-sparql --load data.ttl -q "SELECT * WHERE { ?s ?p ?o }" --format csv

                # CONSTRUCT query with Turtle output
                mercury-sparql --load data.ttl -q "CONSTRUCT { ?s ?p ?o } WHERE { ?s ?p ?o }" --rdf-format ttl

                # Show execution plan
                mercury-sparql --explain "SELECT * WHERE { ?s <http://ex.org/knows> ?o }"

                # Read query from file
                mercury-sparql -d ./mydb --query-file query.rq

                # Interactive REPL with persistent store
                mercury-sparql -d ./mydb --repl

            SUPPORTED RDF FORMATS:
                .ttl, .turtle    Turtle
                .nt, .ntriples   N-Triples
                .rdf, .xml       RDF/XML
                .nq, .nquads     N-Quads
                .trig            TriG
                .jsonld          JSON-LD
            """);
    }
}

internal class CliOptions
{
    public string? LoadFile { get; set; }
    public string? Query { get; set; }
    public string? QueryFile { get; set; }
    public StoreArguments Store { get; } = new(StoreOptions.Path | StoreOptions.Name);
    public bool Create { get; set; }
    public string? Explain { get; set; }
    public OutputFormat Format { get; set; } = OutputFormat.Json;
    public RdfFormat RdfOutputFormat { get; set; } = RdfFormat.NTriples;
    public bool ShowVersion { get; set; }
    public bool ShowHelp { get; set; }
    public bool Repl { get; set; }
    public string? Error { get; set; }

    public SparqlToolOptions ToToolOptions() => new()
    {
        LoadFile = LoadFile,
        Query = Query,
        QueryFile = QueryFile,
        StorePath = Store.ResolvePath(),
        Explain = Explain,
        Format = Format,
        RdfOutputFormat = RdfOutputFormat,
        Repl = Repl
    };
}
