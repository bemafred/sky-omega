// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text.Encodings.Web;
using System.Text.Json;
using SkyOmega.Mercury;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Diagnostics;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Runtime.IO;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Sparql.Protocol;
using SkyOmega.Mercury.Storage;

// Opening the store, the REPL session and the attach client are in Mercury.Serving, shared with mercury-mcp and
// mercuryd (ADR-065 D11).

// Parse command line arguments
var store = new StoreArguments(StoreOptions.Path | StoreOptions.Name | StoreOptions.Profile | StoreOptions.Port |
                               StoreOptions.Certificate | StoreOptions.ServiceConnectTimeout);
bool inMemory = false;
bool showHelp = false;
bool showVersion = false;
bool enableHttp = true;
bool attach = false;
string? attachTo = null;
bool create = false;
bool listStores = false;
string? loadFile = null;
string? bulkLoadFile = null;
string? convertInput = null;
string? convertOutput = null;
bool rebuildIndexes = false;
bool rebuildMphf = false;
bool repairDeletes = false;
bool dryRun = false;
var restoreEvents = new List<(string Graph, DateTimeOffset DeletedAt)>();
long? minFreeSpaceGB = null;
long? loadLimit = null;
string? metricsOutPath = null;
double metricsStateIntervalSeconds = 0;
bool noRepl = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h":
        case "--help":
            showHelp = true;
            break;
        case "-v":
        case "--version":
            showVersion = true;
            break;
        case "-m":
        case "--memory":
            inMemory = true;
            break;
        case "--no-http":
            enableHttp = false;
            break;
        case "-a":
        case "--attach":
            // A store's name may follow; an option that follows is read as an option, a store's among them (ADR-065 D7).
            attach = true;
            if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                attachTo = args[++i];
            break;
        case "--create":
            create = true;
            break;
        case "--list":
            listStores = true;
            break;
        case "--load":
            if (i + 1 < args.Length)
                loadFile = args[++i];
            break;
        case "--bulk-load":
            if (i + 1 < args.Length)
                bulkLoadFile = args[++i];
            break;
        case "--convert":
            if (i + 2 < args.Length)
            {
                convertInput = args[++i];
                convertOutput = args[++i];
            }
            break;
        case "--rebuild-indexes":
            rebuildIndexes = true;
            break;
        case "--rebuild-mphf":
            rebuildMphf = true;
            break;
        case "--repair-deletes":
            repairDeletes = true;
            break;
        case "--dry-run":
            dryRun = true;
            break;
        case "--restore":
        {
            // <graph IRI>@<deletion time as the repair report prints it>, e.g. <urn:g>@2026-05-30T23:25:12.345Z.
            // "(default graph)" names the default graph.
            var spec = i + 1 < args.Length ? args[++i] : "";
            var at = spec.LastIndexOf('@');
            if (at <= 0 || !DateTimeOffset.TryParse(spec[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var deletedAt))
            {
                Console.Error.WriteLine("Error: --restore requires <graph>@<deletion time>, as printed by --repair-deletes --dry-run.");
                return 1;
            }
            var graphIri = spec[..at];
            restoreEvents.Add((graphIri == "(default graph)" ? "" : graphIri, deletedAt));
            break;
        }
        case "--min-free-space":
            if (i + 1 < args.Length && long.TryParse(args[++i], out var gb))
                minFreeSpaceGB = gb;
            break;
        case "--limit":
            if (i + 1 < args.Length && long.TryParse(args[++i], out var lim) && lim >= 0)
                loadLimit = lim;
            else
            {
                Console.Error.WriteLine("Error: --limit requires a non-negative integer.");
                return 1;
            }
            break;
        case "--metrics-out":
            if (i + 1 < args.Length)
                metricsOutPath = args[++i];
            break;
        case "--metrics-state-interval":
            if (i + 1 < args.Length && double.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedInterval) && parsedInterval >= 0)
            {
                metricsStateIntervalSeconds = parsedInterval;
            }
            else
            {
                Console.Error.WriteLine("Error: --metrics-state-interval requires a non-negative number of seconds (0 disables).");
                return 1;
            }
            break;
        case "--no-repl":
            noRepl = true;
            break;
        default:
            switch (store.Read(args, ref i))
            {
                case ArgumentRead.Read:
                    break;
                case ArgumentRead.NotMine:
                    Console.Error.WriteLine($"Error: Unknown option '{args[i]}'.");
                    Console.Error.WriteLine("Use --help for usage information.");
                    return 1;
                case ArgumentRead.LooksLikeSparql:
                    Console.Error.WriteLine($"Error: {store.Error}");
                    Console.Error.WriteLine("The mercury CLI does not execute queries directly from arguments.");
                    Console.Error.WriteLine("Use 'mercury-sparql --query \"...\"' for one-shot queries,");
                    Console.Error.WriteLine("or start the REPL with 'mercury' and type queries interactively.");
                    return 1;
                default:
                    Console.Error.WriteLine($"Error: {store.Error}");
                    return 1;
            }
            break;
    }
}

int httpPort = store.Port ?? MercuryPorts.Cli;

if (showVersion)
{
    Console.WriteLine(ToolVersion.Line("mercury", typeof(Program).Assembly));
    return 0;
}

if (showHelp)
{
    Console.WriteLine("""
        Mercury SPARQL CLI

        Usage: mercury [options] [store-path]

        Options:
          -v, --version              Show version information
          -h, --help                 Show this help message
          -m, --memory               Use a temporary, empty store (deleted on exit)
          -d, --data <path>          Path to data directory
          --store <name>             Named store (e.g., wikidata, fhir). Asks before it makes one that does not exist
          --create                   Make the store --store names, if it does not exist, without asking: for a script
          -p, --port <port>          HTTP port (default: 3031)
          --no-http                  Disable HTTP endpoint
          --certificate <file>       Serve HTTPS, and no HTTP, with the certificate in this PEM file
          --certificate-key <file>   The certificate's key, in a PEM file, under no passphrase
          --service-connect-timeout <seconds>  How long a SERVICE call waits to connect to its endpoint (default: 5)
          --list                     List the stores --store and --attach know by name, and which are in use
          -a, --attach [name]        Attach to the server of the store of that name, mercury-mcp or mercuryd, or of
                                     the store --store or -d gives; with none, the default store's (mcp)
          --load <file>              Load RDF file at startup, then enter REPL
          --bulk-load <file>         Bulk load (GSPO only, no fsync), then enter REPL
          --convert <in> <out>       Streaming format conversion (no store, exits after)
          --rebuild-indexes          Rebuild the secondary indexes from GSPO, then enter REPL. Changes nothing, and says so, when one of them holds an entry GSPO does not
          --rebuild-mphf             Rebuild MPHF (atoms.mphf + atoms.idx) from sealed SortedAtomStore — recovery after MPHF-only failure
          --repair-deletes           Repair history erased by deletes before 1.8.23 (ADR-054): each deleted fact ends at its deletion time, then exit. Stop mercury-mcp first.
          --dry-run                  With --repair-deletes: print every deletion event and what would change, change nothing
          --restore <graph>@<time>   With --repair-deletes: restore that deletion event instead (the delete was the mistake). Time as the dry run prints it
          --profile <Cognitive|Graph|Reference|Minimal>   Storage profile at store creation (default: Cognitive). Atom-store implementation is derived from profile (Reference→Sorted, others→Hash) — no separate flag. All four ADR-029 profiles ship as distinct concrete index implementations.
          --min-free-space <GB>      Minimum free disk space (default: 100 for bulk, 1 otherwise)
          --limit <N>                Cap triples added (--bulk-load/--load) or emitted (--convert) at N
          --metrics-out <file>       Append JSONL metrics records (one per progress tick) for convert/load/rebuild
          --metrics-state-interval <seconds>  Periodic GC/RSS/LOH/disk-free state emission (default 0 = off)
          --no-repl                  Skip the REPL after --load/--bulk-load/--rebuild-indexes/--rebuild-mphf (for profilers, CI, or pipes that stay open)

        Examples:
          mercury                                # Default store (cli)
          mercury --store wikidata               # Named store (wikidata)
          mercury --store wikidata --create --bulk-load data.nt   # Bulk load into a new named store
          mercury --convert data.ttl data.nt     # Convert Turtle to N-Triples
          mercury --store wikidata --rebuild-indexes     # Build GPOS/GOSP/TGSP
          mercury -m                             # Temporary store (deleted on exit)
          mercury --attach kb                    # The REPL of the server of kb
          mercury --attach                       # The REPL of the server of the default store (mcp)

        Inside the REPL:
          :help              Show REPL commands
          :quit              Exit the REPL

        HTTP Endpoint:
          When running, SPARQL is available at http://localhost:{port}/sparql
          Use SERVICE <http://localhost:3030/sparql> to query the default store's server

        SERVICE:
          A query's SERVICE makes mercury send it to any address this machine can reach,
          services that listen only on localhost included; a failure says at most 4 KiB
          of what such a service answers.

        Log:
          mercury.log in the store's directory: each run's start and stop, each store
          opened, and every warning and error a store reported. Read it after a failure.
          A temporary store (-m) has none.
        """);
    return 0;
}

if (listStores)
{
    NamedStores.Write(MercuryPaths.Stores, Console.Out);
    return 0;
}

// A SERVICE call's connect timeout is one for the process, set before the store opens (ADR-066 D5)
if (store.ServiceConnectTimeout is { } serviceConnectTimeout)
    SparqlEngine.ServiceConnectTimeout = serviceConnectTimeout;

// Attach: to the server of the store given or named, mercury-mcp or mercuryd; with none, to the default store's
// (ADR-065 D7, ADR-068 D3). The store is not opened, nor its directory made: the process attached to holds it.
if (attach)
{
    var attachedStore = store.ResolvePath();
    if (attachTo != null && attachedStore != null)
    {
        Console.Error.WriteLine($"Error: --attach names '{attachTo}' and a store is given too: attach to one of them.");
        Console.Error.WriteLine("Use --help for usage information.");
        return 1;
    }
    return await AttachClient.RunToExitCodeAsync(
        attachedStore != null ? AttachTarget.ServerOf(attachedStore) : AttachTarget.Named(attachTo ?? "mcp"),
        Console.Out);
}

// ADR-030 Phase 1 + follow-up: the CLI's load-progress records and the
// JsonlMetricsListener's query/rebuild records share a single writer so every
// --metrics-out line goes through one lock and one buffer. Parallel rebuild
// (Phase 5.1.b) will have multiple consumer threads emitting records concurrently;
// two independent writers (as 1.7.31-1.7.34 had) produce interleaved/torn records
// mid-byte, which destroys downstream analysis. One writer, one truth.
// ADR-035 Phase 7a.2 (Category G): when --metrics-state-interval is set, the listener
// runs a periodic timer that ticks the registered ProcessStateProducers — GC events,
// LOH allocation deltas, RSS/working set, disk-free for the store path.
JsonlMetricsListener? jsonlListener = metricsOutPath != null
    ? new JsonlMetricsListener(
        metricsOutPath,
        stateEmissionInterval: metricsStateIntervalSeconds > 0
            ? TimeSpan.FromSeconds(metricsStateIntervalSeconds)
            : null)
    : null;

var metricsJsonOptions = new JsonSerializerOptions
{
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
};

void WriteMetric(object record)
{
    if (jsonlListener is null) return;
    jsonlListener.WriteLine(JsonSerializer.Serialize(record, metricsJsonOptions));
}

// Handle --convert (no store needed, exits after completion)
if (convertInput != null && convertOutput != null)
{
    Console.WriteLine($"Converting {convertInput} -> {convertOutput}...");
    if (loadLimit.HasValue)
        Console.WriteLine($"Limit:           {loadLimit.Value:N0} triples");
    var convertStart = DateTimeOffset.UtcNow;
    var count = await RdfEngine.ConvertAsync(convertInput, convertOutput, p =>
    {
        var rate = p.Elapsed.TotalSeconds > 0 ? p.TriplesLoaded / p.Elapsed.TotalSeconds : 0;
        Console.Error.Write($"\r  {p.TriplesLoaded:N0} triples  {rate:N0}/sec  {p.Elapsed.TotalSeconds:F1}s");

        WriteMetric(new
        {
            ts = DateTimeOffset.UtcNow.ToString("o"),
            phase = "convert",
            input = convertInput,
            output = convertOutput,
            triples = p.TriplesLoaded,
            triples_per_sec = rate,
            elapsed_sec = p.Elapsed.TotalSeconds,
        });
    }, limit: loadLimit);
    Console.Error.WriteLine();
    Console.WriteLine($"Converted {count:N0} triples.");

    var convertElapsed = DateTimeOffset.UtcNow - convertStart;
    WriteMetric(new
    {
        ts = DateTimeOffset.UtcNow.ToString("o"),
        phase = "convert.summary",
        input = convertInput,
        output = convertOutput,
        triples = count,
        elapsed_sec = convertElapsed.TotalSeconds,
        avg_triples_per_sec = convertElapsed.TotalSeconds > 0 ? count / convertElapsed.TotalSeconds : 0,
    });
    jsonlListener?.Dispose();
    return 0;
}

// The certificate is read before the store opens: with files that cannot serve HTTPS nothing is started (ADR-070 D9)
EndpointCertificate? certificate;
try
{
    certificate = store.ReadCertificate();
}
catch (IOException unservable)
{
    Console.Error.WriteLine($"Error: {unservable.Message}");
    return 1;
}

// Held until the tool has stopped: on Windows its key is in the user's key store meanwhile (ADR-070 Q7)
using var heldCertificate = certificate;

// Open the store, with the log Mercury owns (ADR-061 M7) for a persistent store: what a store reports is there
// after a failure. A temporary session has none.
StoreSession session;
bool isBulkLoad = bulkLoadFile != null;

// Determine minimum free disk space: explicit flag > bulk default (100 GB) > normal default (1 GB)
var minFreeSpace = minFreeSpaceGB.HasValue
    ? minFreeSpaceGB.Value * 1024L * 1024L * 1024L
    : isBulkLoad ? 100L * 1024L * 1024L * 1024L
    : StorageOptions.DefaultMinimumFreeDiskSpace;

if (inMemory)
{
    session = StoreSession.OpenTemporary("cli-session", "mercury");
}
else
{
    var storePath = store.ResolvePath("cli");
    // A store given by its name is made only when that is asked for: a name mistyped would be a new, empty store.
    if (store is { Path: null, Name: { } storeName } && !create && !QuadStorePool.Exists(storePath) &&
        !NewStore.IsWanted(storeName, storePath, store.Profile ?? StoreProfile.Cognitive,
            Console.IsInputRedirected ? null : Console.In, Console.Error))
        return 1;
    try
    {
        // ADR-028 Stage 2 validation knob: when set, honor this exactly as the IAtomStore
        // initial hash capacity (bypasses the bulk-mode 256M floor) so rehash-on-grow
        // is exercised during bulk load. Unset in normal operation.
        long? atomHashOverride = null;
        if (Environment.GetEnvironmentVariable("MERCURY_ATOM_HASH_INITIAL_CAPACITY") is string capVar
            && long.TryParse(capVar, out var parsedCap) && parsedCap > 0)
        {
            atomHashOverride = parsedCap;
            Console.WriteLine($"Override:        MERCURY_ATOM_HASH_INITIAL_CAPACITY={parsedCap:N0} buckets (forces rehash-on-grow)");
        }

        var storeOpts = new StorageOptions
        {
            BulkMode = isBulkLoad,
            MinimumFreeDiskSpace = minFreeSpace,
            AtomHashTableInitialCapacity = atomHashOverride ?? new StorageOptions().AtomHashTableInitialCapacity,
            ForceAtomHashCapacity = atomHashOverride.HasValue,
            // --profile only takes effect at store creation; existing stores honor their
            // persisted store-schema.json regardless of what the caller passed. AtomStore
            // is derived from the profile (StoreSchema.ForProfile) — Reference→Sorted,
            // others→Hash — and is not separately overridable.
            Profile = store.Profile ?? StoreProfile.Cognitive,
        };
        session = StoreSession.Open(storePath, "mercury", ToolVersion.Of(typeof(Program).Assembly), storeOpts);
    }
    catch (StoreInUseException ex)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        // The default store, cli, is mercury's own, and a mercury that holds it has no attach pipe.
        if (store.ResolvePath() is not null)
            Console.Error.WriteLine("If a server holds it, mercury-mcp or mercuryd, attach to it: mercury --attach " +
                                    (store.Path is { } path ? $"-d {path}" : $"--store {store.Name}"));
        Console.Error.WriteLine("Use -m for a temporary, empty store, or --store or -d for another store.");
        return 1;
    }
}

var pool = session.Pool;
var resolvedStorePath = session.Path;
// The store is open, and it logged that. If the log could not take the line, say so now.
if (session.LogWarning is { } logWarning)
    Console.Error.WriteLine(logWarning);

// Attach the already-constructed listener to pool.Active so store events (query +
// rebuild) use the same writer as the CLI's load-progress records. Shared lock,
// shared buffer, no torn writes. ADR-035: register against the umbrella too so any
// future event types (rebuild progress, GC/RSS state, atom-store events, scope
// correlation) flow through the same writer; the QuadStore's reference-equality
// fan-out check prevents double emission for the legacy/umbrella overlap.
if (jsonlListener is not null)
{
    pool.Active.QueryMetricsListener = jsonlListener;
    pool.Active.RebuildMetricsListener = jsonlListener;
    pool.Active.ObservabilityListener = jsonlListener;

    // Category G + B state producers fire only when the timer is active. Category B
    // (atom-store) reads the live IAtomStore via the QuadStore's RegisterAtomStateProducers
    // method; Category G samples process-level state (GC/LOH/RSS/disk-free) with the
    // resolved store path used as the disk-free target.
    if (metricsStateIntervalSeconds > 0)
    {
        ProcessStateProducers.RegisterAll(jsonlListener, diskPath: resolvedStorePath);
        pool.Active.RegisterAtomStateProducers(jsonlListener);
    }
}

// Print startup diagnostics when loading or rebuilding
if (loadFile != null || bulkLoadFile != null || rebuildIndexes || rebuildMphf)
{
    var freeSpace = DiskSpaceGuard.GetAvailableSpace(resolvedStorePath);
    Console.WriteLine($"Store:           {resolvedStorePath}");
    Console.WriteLine($"Profile:         {pool.Active.Schema.Profile}");
    Console.WriteLine($"AtomStore:       {pool.Active.Schema.AtomStore}");
    Console.WriteLine($"Index state:     {pool.Active.IndexState}");
    if (isBulkLoad)
        Console.WriteLine($"Mode:            bulk (GSPO only, no fsync)");
    if (freeSpace >= 0)
        Console.WriteLine($"Free disk space: {freeSpace / (1024.0 * 1024 * 1024):F1} GB");
    Console.WriteLine($"Min free space:  {minFreeSpace / (1024.0 * 1024 * 1024):F0} GB");
    var poolOverride = Environment.GetEnvironmentVariable("MERCURY_MERGE_POOL_SIZE");
    if (!string.IsNullOrEmpty(poolOverride))
        Console.WriteLine($"Pool override:   MERCURY_MERGE_POOL_SIZE={poolOverride}");
    if (loadLimit.HasValue)
        Console.WriteLine($"Limit:           {loadLimit.Value:N0} triples");
    Console.WriteLine();
}

// ADR-054 D7: repair the valid-time history pre-ADR-054 deletes erased, then exit. Runs with no HTTP endpoint and
// no REPL; the store must not be open in another process (mercury-mcp stopped).
if (repairDeletes)
{
    if (restoreEvents.Count > 0 && dryRun)
        Console.WriteLine("Dry run: the --restore events are shown with action 'restore'; nothing is changed.");
    var (ended, restored, left) = pool.Active.RepairDeletes(restoreEvents, dryRun, Console.Out);
    session.Dispose();
    Console.WriteLine(dryRun
        ? $"Dry run complete: {ended} would end, {restored} would be restored, {left} left."
        : $"Repair complete: {ended} ended, {restored} restored, {left} left.");
    return 0;
}

// Start HTTP server if enabled
SparqlHttpServer? httpServer = null;
if (enableHttp)
{
    try
    {
        httpServer = session.CreateHttpServer(store.Hosts, httpPort, enableUpdates: true, certificate: certificate);

        httpServer.Start();
        Console.WriteLine($"HTTP endpoint: {httpServer.BaseUris[0]}sparql");
        if (certificate is not null)
        {
            Console.WriteLine($"Certificate: {certificate}");
            if (certificate.WhyClientsRefuseIt(DateTime.UtcNow) is { } outOfDate)
                Console.WriteLine($"Warning: {outOfDate}");
        }

        // Whether the default store is served on its port (ADR-068 D4)
        if (await IsEndpointAlive(MercuryPorts.GetEndpoint(MercuryPorts.Mcp)))
        {
            Console.WriteLine($"The default store's server detected - SERVICE <{MercuryPorts.GetEndpoint(MercuryPorts.Mcp)}>");
        }
        Console.WriteLine();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Warning: Could not start HTTP server on port {httpPort}: {ex.Message}");
        Console.WriteLine("Continuing without HTTP endpoint.");
        Console.WriteLine();
        httpServer = null;
    }
}

// Handle startup actions (before REPL)
var fileToLoad = bulkLoadFile ?? loadFile;
if (fileToLoad != null)
{
    var mode = bulkLoadFile != null ? "bulk" : "standard";
    Console.WriteLine($"Loading {fileToLoad} ({mode})...");
    Console.WriteLine();

    var lastDisplayTime = DateTimeOffset.MinValue;
    var loadStartTime = DateTimeOffset.UtcNow;

    var count = await RdfEngine.LoadFileAsync(pool.Active, fileToLoad, onProgress: p =>
    {
        // Metrics file gets every progress callback (denser than terminal display)
        WriteMetric(new
        {
            ts = DateTimeOffset.UtcNow.ToString("o"),
            phase = "load",
            mode,
            file = fileToLoad,
            triples = p.TriplesLoaded,
            triples_per_sec_avg = p.TriplesPerSecond,
            triples_per_sec_recent = p.RecentTriplesPerSecond,
            gc_heap_bytes = p.GcHeapBytes,
            working_set_bytes = p.WorkingSetBytes,
            elapsed_sec = p.Elapsed.TotalSeconds,
        });

        // Throttle terminal display to every 10 seconds
        var now = DateTimeOffset.UtcNow;
        if ((now - lastDisplayTime).TotalSeconds < 10) return;
        lastDisplayTime = now;

        var elapsed = p.Elapsed;
        var gcMB = p.GcHeapBytes / (1024.0 * 1024);
        var wsMB = p.WorkingSetBytes / (1024.0 * 1024);

        Console.Error.WriteLine(
            $"  {elapsed:hh\\:mm\\:ss}  " +
            $"{p.TriplesLoaded:N0} triples  " +
            $"avg {p.TriplesPerSecond:N0}/sec  " +
            $"recent {p.RecentTriplesPerSecond:N0}/sec  " +
            $"GC {gcMB:N0} MB  " +
            $"RSS {wsMB:N0} MB");
    }, limit: loadLimit);

    // ADR-033: Reference bulk-load defers all GSPO writes through an external sorter
    // for sequential append. Drain it here so the wall-clock summary includes the
    // sorted-merge phase (otherwise the drain would happen at process Dispose, after
    // our timing window).
    if (isBulkLoad)
    {
        pool.Active.FlushToDisk();
    }

    Console.Error.WriteLine();

    // Summary
    var totalElapsed = DateTimeOffset.UtcNow - loadStartTime;
    var avgRate = totalElapsed.TotalSeconds > 0 ? count / totalElapsed.TotalSeconds : 0;
    var finalGcMB = GC.GetTotalMemory(false) / (1024.0 * 1024);
    var finalWsMB = Environment.WorkingSet / (1024.0 * 1024);
    var freeAfter = DiskSpaceGuard.GetAvailableSpace(resolvedStorePath);

    Console.WriteLine($"--- Load complete ---");
    Console.WriteLine($"  Triples:       {count:N0}");
    Console.WriteLine($"  Elapsed:       {totalElapsed:hh\\:mm\\:ss}");
    Console.WriteLine($"  Avg rate:      {avgRate:N0} triples/sec");
    Console.WriteLine($"  GC heap:       {finalGcMB:N0} MB");
    Console.WriteLine($"  Working set:   {finalWsMB:N0} MB");
    Console.WriteLine($"  Free disk:     {freeAfter / (1024.0 * 1024 * 1024):F1} GB");
    Console.WriteLine();

    WriteMetric(new
    {
        ts = DateTimeOffset.UtcNow.ToString("o"),
        phase = "load.summary",
        mode,
        file = fileToLoad,
        triples = count,
        elapsed_sec = totalElapsed.TotalSeconds,
        avg_triples_per_sec = avgRate,
        gc_heap_bytes = (long)(finalGcMB * 1024 * 1024),
        working_set_bytes = (long)(finalWsMB * 1024 * 1024),
        free_disk_bytes = freeAfter,
    });
}

if (rebuildMphf)
{
    Console.WriteLine("Rebuilding MPHF (atoms.mphf + atoms.idx) from sealed SortedAtomStore...");
    var mphfStart = DateTimeOffset.UtcNow;
    pool.Active.RebuildMphf(jsonlListener);
    var mphfElapsed = DateTimeOffset.UtcNow - mphfStart;
    WriteMetric(new
    {
        ts = DateTimeOffset.UtcNow.ToString("o"),
        phase = "rebuild_mphf.summary",
        elapsed_sec = mphfElapsed.TotalSeconds,
    });
    Console.WriteLine($"MPHF rebuilt in {mphfElapsed.TotalSeconds:F1}s.");
}

if (rebuildIndexes)
{
    Console.WriteLine("Rebuilding secondary indexes...");
    var rebuildStart = DateTimeOffset.UtcNow;
    pool.Active.RebuildSecondaryIndexes((name, entries) =>
    {
        Console.Error.WriteLine($"  {name}: {entries:N0} entries");
        WriteMetric(new
        {
            ts = DateTimeOffset.UtcNow.ToString("o"),
            phase = "rebuild",
            index = name,
            entries,
        });
    });
    var rebuildElapsed = DateTimeOffset.UtcNow - rebuildStart;
    WriteMetric(new
    {
        ts = DateTimeOffset.UtcNow.ToString("o"),
        phase = "rebuild.summary",
        elapsed_sec = rebuildElapsed.TotalSeconds,
    });
    Console.WriteLine("Secondary indexes rebuilt.");
}

// Flush/close metrics file before entering REPL
jsonlListener?.Dispose();

// Run the REPL, with every command the CLI offers.
// A prune is for a store that nothing else reads or writes: it is offered only when the store is served by no endpoint
// (ADR-066 D8).
// The pool is closed on the way out, also when the REPL throws; the log is left open then, for the line about the
// exception that nothing handled.
using (pool)
using (httpServer)
using (var repl = ReplSessions.Create(session,
    (httpServer is null ? ReplCommands.Prune : ReplCommands.None)
    | ReplCommands.Attach | ReplCommands.Load | ReplCommands.Convert | ReplCommands.RebuildIndexes))
{
    // --no-repl is the explicit opt-out for profilers, CI, and Rider run configs
    // that hold stdin open with no data (which would hang the REPL in read()).
    // Piped stdin with EOF (echo/cat/heredoc) works fine without the flag — the
    // REPL reads lines until EOF and exits.
    if (!noRepl)
    {
        repl.RunInteractive();
    }
}

// The store is closed; the stop goes to its log.
session.Dispose();
return 0;

// --- Helper functions ---

static async Task<bool> IsEndpointAlive(string url)
{
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        var response = await client.GetAsync(url);
        return response.IsSuccessStatusCode;
    }
    catch
    {
        return false;
    }
}

