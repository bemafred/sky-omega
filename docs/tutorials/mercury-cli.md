# Mercury CLI

A deep-dive reference for the Mercury SPARQL REPL. Covers every startup mode,
REPL command, data loading pattern, HTTP endpoint, MCP attachment, store
management, and pruning workflow.

> **New here?** Start with [Getting Started](getting-started.md) for a
> 30-minute walkthrough from clone to first query.

---

## Starting Modes

Mercury has three starting modes that control where data is stored.

### Persistent store (default)

```bash
mercury
```

Opens (or creates) the default persistent store. Data survives between sessions.
The store location is platform-dependent -- see [Store Management](#store-management)
for details.

### Temporary store

```bash
mercury -m
```

Creates a temporary, empty store that is deleted when you exit the REPL. Useful for
experiments, demos, and throwaway exploration.

### Custom store path

```bash
mercury ./mydata
```

Opens a store at the given directory. If the directory does not exist, Mercury
creates it. You can also use the long-form flag:

```bash
mercury -d /path/to/store
```

### Store by name

```bash
mercury --store wikidata
```

Opens the store of that name in the stores' directory (see
[Store Management](#store-management)). When there is none, Mercury asks before it
makes one, since a name mistyped would open a new, empty store:

```
There is no store 'wikidta' at /home/you/.local/share/SkyOmega/stores/wikidta.
Make it, with the Cognitive profile? [y/N]
```

In a script nobody is there to answer, and the command ends with exit 1. Give
`--create` there:

```bash
mercury --store wikidata --create --profile Reference --bulk-load data.nt
```

`mercury --list` names the stores there are, and says which of them a process holds:

```
Stores in /home/you/.local/share/SkyOmega/stores:
  cli
  mcp       in use
  wikidata
```

A store opened by its path (`-d`) can be anywhere, and is not listed. On Linux and
macOS a link in the stores' directory gives it a name:
`ln -s /data/wikidata ~/.local/share/SkyOmega/stores/wikidata`.

One process holds a store at a time. When a server holds it, `--store` is refused, and
the message says how to [attach](#attaching-to-a-stores-server) to the server instead.

### Full CLI reference

```
Usage: mercury [options] [store-path]

Options:
  -v, --version            Show version information
  -h, --help               Show this help message
  -m, --memory             Use a temporary, empty store (deleted on exit)
  -d, --data <path>        Path to data directory
  --store <name>           Named store. Asks before it makes one that does not exist
  --create                 Make the store --store names, if it does not exist, without asking
  --list                   List the named stores, and which are in use
  -p, --port <port>        HTTP port (default: 3031)
  --no-http                Disable HTTP endpoint
  --certificate <file>     Serve HTTPS, and no HTTP, with the certificate in this PEM file
  --certificate-key <file> The certificate's key, in a PEM file, under no passphrase
  -a, --attach [name]      Attach to the server of the store of that name, mercury-mcp or mercuryd,
                           or of the store --store or -d gives; with none, the default store's (mcp)
```

---

## REPL Commands

All REPL commands start with a colon. Type `:help` at any time for a quick
reminder.

| Command | Aliases | Description |
|---------|---------|-------------|
| `:help` | `:h`, `:?` | Show the built-in help text |
| `:prefixes` | `:p` | List all registered prefixes |
| `:stats` | `:s` | Show store statistics (quads, atoms, WAL state) |
| `:clear` | | Clear query history |
| `:reset` | | Reset session -- restores default prefixes, clears history |
| `:history` | | Show numbered query history |
| `:graphs` | | List all named graphs in the store |
| `:count [pattern]` | | Count triples, optionally matching a pattern |
| `:prune [options]` | | Compact the store (see [Pruning](#pruning)) |
| `:quit` | `:q`, `:exit` | Exit the REPL |

### PREFIX and BASE declarations

PREFIX declarations are sticky -- once registered, they apply to every query
for the rest of the session:

```
cli> PREFIX proj: <http://example.org/project/>
Prefix 'proj:' registered as <http://example.org/project/>

cli> SELECT ?name WHERE { proj:alpha rdfs:label ?name }
```

BASE works the same way:

```
cli> BASE <http://example.org/>
Base IRI set to <http://example.org/>
```

To restore only the default prefixes, use `:reset`.

### Pre-registered prefixes

The following prefixes are available without any PREFIX declaration:

| Prefix | Namespace |
|--------|-----------|
| `rdf` | `http://www.w3.org/1999/02/22-rdf-syntax-ns#` |
| `rdfs` | `http://www.w3.org/2000/01/rdf-schema#` |
| `xsd` | `http://www.w3.org/2001/XMLSchema#` |
| `owl` | `http://www.w3.org/2002/07/owl#` |
| `foaf` | `http://xmlns.com/foaf/0.1/` |
| `dc` | `http://purl.org/dc/elements/1.1/` |
| `dcterms` | `http://purl.org/dc/terms/` |
| `skos` | `http://www.w3.org/2004/02/skos/core#` |
| `schema` | `http://schema.org/` |
| `ex` | `http://example.org/` |

### Multi-line input

The REPL detects unclosed braces and switches to continuation mode
automatically. You do not need any special syntax:

```
cli> INSERT DATA {
      ->   ex:alice foaf:name "Alice" .
      ->   ex:alice foaf:knows ex:bob .
      -> }
```

An empty line or a line ending with `;` also terminates multi-line input.

### The :count command

Without arguments, `:count` returns the total number of triples:

```
cli> :count
Count: 42
```

With a pattern argument, it counts matching triples:

```
cli> :count ?s foaf:knows ?o
Count: 7
```

### The :stats command

```
cli> :stats
Store Statistics:
  Profile:         Cognitive
  Quads:           1,234 remembered now
  Held:            1,301 periods, the forgotten ones too
  Atoms:           567
  Storage:         12.3 MB

Write-Ahead Log:
  Current TxId:    89
  Last Checkpoint: 85
  Log Size:        128 KB

Session:
  Prefixes:        12
  History:         5 queries
```

---

## Loading Data

Mercury supports loading RDF data from local files and remote URLs using the
SPARQL `LOAD` command.

### Loading from a local file

File URIs must be absolute paths:

```
cli> LOAD <file:///Users/you/data/people.ttl>
```

Mercury detects the RDF format from the file extension. Supported extensions
include `.ttl` (Turtle), `.nt` (N-Triples), `.nq` (N-Quads), `.trig` (TriG),
`.rdf` (RDF/XML), and `.jsonld` (JSON-LD).

### Loading from a remote URL

```
cli> LOAD <http://example.org/data/vocabulary.ttl>
```

Remote loading uses content negotiation to determine the format.

### Loading into a named graph

Use the `INTO GRAPH` clause to load data into a specific named graph:

```
cli> LOAD <file:///Users/you/data/people.ttl> INTO GRAPH <http://example.org/people>
```

### Verifying loaded data

After loading, check the triple count and run a quick query:

```
cli> :count
Count: 1,234

cli> SELECT ?s ?p ?o WHERE { ?s ?p ?o } LIMIT 5
```

If you loaded into a named graph, list the graphs first:

```
cli> :graphs
Named graphs (1):
  <http://example.org/people>

cli> SELECT ?s ?p ?o WHERE {
      ->   GRAPH <http://example.org/people> { ?s ?p ?o }
      -> } LIMIT 5
```

---

## Query Workflows

### SELECT queries

SELECT is the most common query type. It returns a table of variable bindings:

```
cli> SELECT ?person ?name WHERE {
      ->   ?person foaf:name ?name .
      -> } ORDER BY ?name LIMIT 10
| person                     | name    |
|----------------------------|---------|
| <http://example.org/alice> | "Alice" |
| <http://example.org/bob>   | "Bob"   |

2 results (parse: 0.1ms, exec: 1.2ms)
```

**Aggregation:**

```
cli> SELECT ?type (COUNT(?s) AS ?count) WHERE {
      ->   ?s rdf:type ?type .
      -> } GROUP BY ?type ORDER BY DESC(?count)
```

**OPTIONAL and FILTER:**

```
cli> SELECT ?person ?name ?email WHERE {
      ->   ?person foaf:name ?name .
      ->   OPTIONAL { ?person foaf:mbox ?email }
      ->   FILTER(CONTAINS(?name, "Al"))
      -> }
```

### ASK queries

ASK returns a boolean -- does any matching data exist?

```
cli> ASK { ex:alice foaf:knows ex:bob }
true (parse: 0.1ms, exec: 0.3ms)
```

### CONSTRUCT queries

CONSTRUCT builds an RDF graph from query results:

```
cli> CONSTRUCT {
      ->   ?person schema:name ?name .
      -> } WHERE {
      ->   ?person foaf:name ?name .
      -> }
<http://example.org/alice> <http://schema.org/name> "Alice" .
<http://example.org/bob> <http://schema.org/name> "Bob" .

2 triples (parse: 0.1ms, exec: 0.8ms)
```

### DESCRIBE queries

DESCRIBE returns all known triples about a resource:

```
cli> DESCRIBE ex:alice
```

### Cross-graph queries

Query across multiple named graphs:

```
cli> SELECT ?g ?s ?p ?o WHERE {
      ->   GRAPH ?g { ?s ?p ?o }
      -> } LIMIT 10
```

### Memory time

The CLI store is Cognitive: it keeps when each triple was memorized and when it was forgotten. The words of
Cognitive SPARQL read those times (see [Memory Time](temporal-rdf.md)):

```
cli> SELECT ?name ?when WHERE {
      ->   ex:alice foaf:name ?name MEMORIZED ?when .
      -> }

cli> SELECT ?name WHERE {
      ->   ex:alice foaf:name ?name MEMORIZED SINCE "2025-06-01"^^xsd:date .
      -> }

cli> SELECT ?name ?forgotten WHERE {
      ->   ex:alice foaf:name ?name FORGOTTEN ?forgotten .
      -> }
```

The first gives each name with the time it was memorized; the second, the names memorized since June 2025; the
third, every name ever memorized, with the time it was forgotten, unbound for a name that is still remembered.

### Federated queries (SERVICE)

If the MCP server is running, you can query it from the CLI using SERVICE:

```
cli> SELECT ?s ?p ?o WHERE {
      ->   SERVICE <http://localhost:3030/sparql> {
      ->     ?s ?p ?o
      ->   }
      -> } LIMIT 5
```

Mercury detects a server of the default store on port 3030 and prints a hint at
startup.

---

## The HTTP Endpoint

When Mercury starts, it exposes a SPARQL HTTP endpoint at
`http://localhost:3031/sparql` (unless you pass `--no-http`).

### Query via GET

```bash
curl -G http://localhost:3031/sparql \
  --data-urlencode "query=SELECT ?s ?p ?o WHERE { ?s ?p ?o } LIMIT 5"
```

### Query via POST (form-encoded)

```bash
curl -X POST http://localhost:3031/sparql \
  -H "Content-Type: application/x-www-form-urlencoded" \
  --data-urlencode "query=SELECT ?s ?p ?o WHERE { ?s ?p ?o } LIMIT 5"
```

### Query via POST (direct body)

```bash
curl -X POST http://localhost:3031/sparql \
  -H "Content-Type: application/sparql-query" \
  -d "SELECT ?s ?p ?o WHERE { ?s ?p ?o } LIMIT 5"
```

### Content negotiation

Request a specific result format via the Accept header:

```bash
# JSON (default)
curl -G http://localhost:3031/sparql \
  -H "Accept: application/sparql-results+json" \
  --data-urlencode "query=SELECT ?s WHERE { ?s ?p ?o } LIMIT 3"

# XML
curl -G http://localhost:3031/sparql \
  -H "Accept: application/sparql-results+xml" \
  --data-urlencode "query=SELECT ?s WHERE { ?s ?p ?o } LIMIT 3"

# CSV
curl -G http://localhost:3031/sparql \
  -H "Accept: text/csv" \
  --data-urlencode "query=SELECT ?s WHERE { ?s ?p ?o } LIMIT 3"

# TSV
curl -G http://localhost:3031/sparql \
  -H "Accept: text/tab-separated-values" \
  --data-urlencode "query=SELECT ?s WHERE { ?s ?p ?o } LIMIT 3"
```

### SPARQL Update via HTTP

The CLI endpoint supports updates on the `/sparql/update` path:

```bash
curl -X POST http://localhost:3031/sparql/update \
  -H "Content-Type: application/sparql-update" \
  -d 'INSERT DATA { <http://example.org/x> <http://example.org/p> "hello" }'
```

### Service description

A GET to `/sparql` with no query parameter returns a Turtle service description:

```bash
curl http://localhost:3031/sparql
```

### Changing the port

Use `-p` to listen on a different port:

```bash
mercury -p 8080
```

The endpoint will be at `http://localhost:8080/sparql`.

### Disabling HTTP

If you do not need the HTTP endpoint (for example, to avoid port conflicts),
pass `--no-http`:

```bash
mercury --no-http
```

---

## Attaching to a Store's Server

The `--attach` flag connects the CLI REPL to the server of a store, at the
store's attach socket: `<store>/mercury.sock` on Linux and macOS, the pipe
`mercury-<full path of the store>` on Windows
([ADR-068](../adrs/mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md) D3).
One process holds a store, mercury-mcp or mercuryd, and mercury names the store
it attaches to, not the tool. This lets you inspect and query the store that
Claude (or another MCP client) is using. The store is not opened, and attaching
makes no directory.

### Attach to the default store's server

```bash
mercury --attach
```

This connects to the server of the default store, `mcp`: the store Claude reads
and writes through mercury-mcp. `mercury --attach mcp` and `mercury -a` are the
same.

### Attach to another store's server

With a store's name, or a store given by `--store` or `-d`, `--attach` attaches to the
server of that store, mercury-mcp or mercuryd
([ADR-065](../adrs/mercury/ADR-065-mercuryd.md) D7). The first two are the same:

```bash
mercury -a sky
mercury --attach --store sky
mercury --attach -d /path/to/store
ssh -t <machine> mercury --attach --store shared   # from another machine
```

### What you can do in attach mode

Attach mode gives you a full REPL session against the remote store. You can run
queries, inspect statistics, list graphs, and even execute updates. This is
particularly useful for:

- Inspecting what Claude has stored via the MCP server
- Debugging semantic memory issues
- Running ad-hoc queries against MCP data without restarting Claude

```bash
$ mercury --attach
Attaching to the server of /home/you/.local/share/SkyOmega/stores/mcp via pipe '/home/you/.local/share/SkyOmega/stores/mcp/mercury.sock'...
Connected to Mercury MCP (store: /home/you/.local/share/SkyOmega/stores/mcp)

mcp> :stats
Store Statistics:
  Profile:         Cognitive
  Quads:           2,456 remembered now
  Held:            2,611 periods, the forgotten ones too
  Atoms:           891
  ...

mcp> SELECT ?s ?p ?o WHERE { ?s ?p ?o } LIMIT 5
```

> **Note:** The store's server must be running before you attach. If it is not
> running, you will see: `Error: Could not connect to the server of <store>. Is it running?`

For details on setting up the MCP server, see
[Mercury MCP Server](mercury-mcp.md).

---

## Store Management

### Store locations

Mercury uses `MercuryPaths.Store(name)` to resolve the platform-specific store
directory. The directory is created automatically on first use.

| Platform | CLI store path | MCP store path |
|----------|---------------|----------------|
| macOS | `~/Library/SkyOmega/stores/cli/` | `~/Library/SkyOmega/stores/mcp/` |
| Linux | `~/.local/share/SkyOmega/stores/cli/` | `~/.local/share/SkyOmega/stores/mcp/` |
| Windows | `%LOCALAPPDATA%\SkyOmega\stores\cli\` | `%LOCALAPPDATA%\SkyOmega\stores\mcp\` |

### What is inside a store directory

A store directory contains several memory-mapped files:

- **Index files** (GSPO, GPOS, GOSP, TGSPO) -- B+Tree indexes for quad lookup
- **Atom store** -- string interning with hash index
- **WAL** -- write-ahead log for crash recovery
- **Trigram index** (optional) -- full-text search support

You should not modify these files directly.

### Backup

To back up a store, copy the entire directory while Mercury is not running:

```bash
# Stop mercury first, then:
STORES=~/Library/SkyOmega/stores         # macOS
# STORES=~/.local/share/SkyOmega/stores  # Linux
cp -r "$STORES/cli/" ~/backups/cli-backup-$(date +%Y%m%d)/
```

### Fresh start

To start with a clean store, delete the store directory:

```bash
STORES=~/Library/SkyOmega/stores         # macOS
# STORES=~/.local/share/SkyOmega/stores  # Linux
rm -rf "${STORES:?}/cli/"
```

The next time you run `mercury`, a fresh store is created automatically.

### Using a custom location

For project-specific data, point Mercury at a directory inside your project:

```bash
mercury ./data/knowledge-graph
```

This is useful when you want the store to live alongside your code and be
version-controlled (though the binary store files are typically gitignored).

---

## Pruning

Pruning compacts the store: what is remembered is copied, each memory with the
time it was memorized, and what is forgotten is left out. It uses a
copy-and-switch pattern: data is transferred from the primary store to a fresh
secondary store, then the stores are swapped. See
[Pruning and Maintenance](pruning-and-maintenance.md).

A prune is for a store that nothing else reads or writes, so `:prune` is offered
only in a mercury that serves no endpoint: start it with `mercury --no-http`. In
a mercury that serves its store over HTTP, and in a session attached to
mercury-mcp or mercuryd, `:prune` is refused and the store is left as it was.

### Basic prune

```
cli> :prune
Prune complete:
  Quads scanned: 1,234
  Quads written: 1,100
  Space saved:   45.2 MB
  Duration:      320ms
```

### Dry run

Preview what a prune would do without writing anything:

```
cli> :prune --dry-run
Prune dry-run complete:
  Quads scanned: 1,234
  Quads written: 1,100
  Duration:      280ms
```

### Excluding graphs

Exclude specific named graphs from the pruned store:

```
cli> :prune --exclude-graph <http://example.org/temp>
```

Multiple exclusions are supported:

```
cli> :prune --exclude-graph <http://example.org/temp> --exclude-graph <http://example.org/scratch>
```

### Excluding predicates

Exclude triples with specific predicates:

```
cli> :prune --exclude-predicate <http://example.org/debug>
```

### Combining options

Options can be combined freely:

```
cli> :prune --dry-run --exclude-graph <http://example.org/temp> --exclude-predicate <http://example.org/debug>
```

The `--history` option of earlier versions is gone and is refused: there is one way to prune.

---

## Tips and Recipes

### Explore an unknown dataset

```
cli> :count
cli> :graphs
cli> SELECT DISTINCT ?type WHERE { ?s rdf:type ?type }
cli> SELECT ?p (COUNT(?s) AS ?count) WHERE { ?s ?p ?o } GROUP BY ?p ORDER BY DESC(?count)
```

### Export data as Turtle

Use CONSTRUCT to extract triples, then pipe through the HTTP endpoint:

```bash
curl -G http://localhost:3031/sparql \
  -H "Accept: text/turtle" \
  --data-urlencode "query=CONSTRUCT { ?s ?p ?o } WHERE { ?s ?p ?o }" \
  > export.ttl
```

### Query both CLI and MCP stores

Run the CLI and use SERVICE to federate across both stores:

```
cli> SELECT ?s ?p ?o WHERE {
      ->   SERVICE <http://localhost:3030/sparql> {
      ->     ?s ?p ?o
      ->   }
      -> } LIMIT 10
```

### Non-interactive use (piped input)

Mercury detects piped input and runs without prompts or color:

```bash
echo 'SELECT ?s ?p ?o WHERE { ?s ?p ?o } LIMIT 5' | mercury
```

---

## See Also

- [Getting Started](getting-started.md) -- first-time setup and installation
- [Mercury MCP Server](mercury-mcp.md) -- using Mercury as a Claude MCP tool
