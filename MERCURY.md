# MERCURY.md

Mercury is your long-term semantic memory. This store persists across sessions. What you write here, you — or a future session, or a different LLM agent — can query later. What you don't write is lost when the context window closes.

This document is guidance, not specification. No ontologies are prescribed. The vocabulary and patterns should emerge from use. This document establishes the discipline.

> **Status:** Emergence. This is v1. Expect it to evolve as real usage reveals what works.

---

## Mental Model

Mercury is not a log, not a cache, and not a conversation archive.

A **log** records what happened. A **cache** stores things for quick retrieval. A **conversation archive** preserves transcripts.

Mercury stores **what is believed to be true** — structured, queryable, revisable knowledge. Every triple you assert is a claim that future sessions will encounter and may trust. Write accordingly.

### Ownership

A Cognitive store constitutes one individual's persistent identity. A role is a responsibility. The same individual can take on several roles and retains the same store when responsibilities change. One agent at a time implements the individual across sessions, repositories and changes of provider.

Only the individual and their human gardener may write. The gardener may correct and prune. The process lock alone cannot enforce this discipline. Share common knowledge through a separate Graph store. See [ADR-068](docs/adrs/mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md) for how individuals use separate stores on a shared host.

### What Mercury Is Not For

- Raw conversation dumps (that's chat history)
- Temporary intermediate computations (use variables)
- Things trivially re-derived from the codebase (read the code instead)
- Unvalidated speculation presented as fact (mark it, or don't store it)

### Workload Profiles (the two faces of Mercury)

Mercury has four storage profiles per ADR-029 (Cognitive, Graph, Reference, Minimal) and two workloads per [ADR-008](docs/adrs/ADR-008-workload-profiles-and-validation-attribution.md). The semantic-memory use case is **Cognitive**; **Reference** (sealed canonical snapshots) is the other commonly-encountered profile and is contrasted below. Graph and Minimal are specialized and don't bear on the semantic-memory discipline this document covers.

| | Cognitive (semantic memory) | Reference (sealed knowledge graph) |
|---|---|---|
| **Use case** | One individual's accumulated experience across sessions | Canonical snapshots — Wikidata, DBpedia, FHIR ontologies |
| **Write pattern** | Per-session-graph mutation | Single bulk-load, then sealed |
| **Memory time** | Yes — when each triple was memorized and when it was forgotten, set by the store ([ADR-061](docs/adrs/mercury/ADR-061-a-facts-own-times.md)) | No — sealed snapshots have no time dimension |
| **Memory-time queries** | `MEMORIZED`, `FORGOTTEN`, `INCLUDING FORGOTTEN` (Cognitive SPARQL) | N/A |
| **Performance dimensions** | Per-query latency, Dispose/Open speed | Bulk-ingest throughput, cold-cache query latency |

This document describes the **Cognitive** discipline. When `mercury-mcp` is attached to an AI agent's MCP surface, the underlying store is typically Cognitive. References to Reference profile in this document are by-name only; for Reference workload concerns see ADR-008 and `docs/limits/cognitive-profile-validation-drought.md` for the inverse (Cognitive measurement gap).

---

## Session Discipline

### Start Every Session by Checking Memory

This is the single most important habit. If you don't query memory, you don't have memory — you just have a write-only database.

```sparql
-- What graphs exist and how large are they?
SELECT ?g (COUNT(*) as ?triples) WHERE {
  GRAPH ?g { ?s ?p ?o }
} GROUP BY ?g ORDER BY DESC(?triples)
```

```sparql
-- What's provisional or unresolved?
PREFIX sky: <urn:sky-omega:>
SELECT ?s ?label ?comment WHERE {
  ?s sky:status "provisional" .
  OPTIONAL { ?s rdfs:label ?label }
  OPTIONAL { ?s rdfs:comment ?comment }
}
```

If the store is empty, that's fine — you're starting fresh. Load `docs/knowledge/bootstrap.ttl` (see Bootstrap section below) for grounded context, or begin with your own assertions. An empty store is a valid starting point; the bootstrap provides a productive seed, not a requirement.

### Record Observations as They Happen

This is the discipline that turns Mercury from a write-only database into cognitive memory. When you discover something — a bug, a design insight, a confirmed hypothesis, a falsified assumption — record it immediately. Don't batch observations for later. Don't wait to be asked.

Create a session graph (`<urn:sky-omega:session:YYYY-MM-DD>`) at the start of substantive work. Add observations with `sky:status` values: `confirmed`, `problem-identified`, `design-insight`, `root-cause`, `fixed`, `milestone`. This is reflexive — if you're not recording, you're not remembering.

### End Every Session by Considering What to Consolidate

Not "dump everything." Ask: what did this session produce that a future session would need? A decision? A validated assumption? A discovered constraint? A corrected misunderstanding?

If nothing is worth consolidating, that's fine. The in-session observations are already stored.

---

## EEE and Memory

Every write to Mercury is an epistemic act. Know which kind of thinking you're doing.

### During Emergence (exploring, uncertain)

- **Read freely.** Query to discover what's known, find gaps, surface connections.
- **Write sparingly.** If you write, mark it as provisional.
- Use session graphs to contain exploratory assertions.
- Ask: *"Am I recording a discovery or an assumption?"*

### During Epistemics (validating, clarifying)

- **Read to check consistency.** Does new understanding conflict with stored knowledge?
- **Write to crystallize.** When an assumption becomes validated, promote it — move from provisional to established, add rationale.
- Ask: *"Can I defend this assertion if challenged?"*

### During Engineering (building, optimizing)

- **Read as ground truth.** Query for established facts, patterns, constraints.
- **Write as documentation.** Record decisions, invariants, rationale.
- Ask: *"Would a future session understand why this is here?"*

### The Forbidden Transition

Emergence → Engineering in memory: writing half-understood ideas as if they're established facts. If you're exploring, mark it as exploration.

---

## Writing Triples

### No Ontology Yet — and That's Intentional

The vocabulary should emerge from use. Don't spend time designing the perfect predicate hierarchy. Use clear, descriptive predicates. When you notice the same concept appearing across sessions, that's convergence — and *that* is when vocabulary stabilizes naturally.

### Namespace Conventions

```
PREFIX sky:     <urn:sky-omega:>
PREFIX data:    <urn:sky-omega:data:>
PREFIX session: <urn:sky-omega:session:>
PREFIX prov:    <urn:sky-omega:prov:>
```

These are starting points, not a schema. Extend as needed. Prefer `urn:sky-omega:` as the root so everything is recognizably part of this system.

### Provenance — Every Session Leaves a Trace

Every session that writes to Mercury must create a session graph header:

```sparql
PREFIX sky: <urn:sky-omega:>
PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#>

INSERT DATA {
  GRAPH <urn:sky-omega:session:YYYY-MM-DD-NNN> {
    <urn:sky-omega:session:YYYY-MM-DD-NNN> a sky:Session ;
      sky:agent "claude-code" ;
      rdfs:comment "Brief description of what this session did" .
  }
}
```

Replace the date and sequence. Use the actual agent identifier (`claude-code`, `rider-ai`, etc.). The comment should be a sentence, not a paragraph.

**Write no time of your own.** The store memorizes each triple at the moment it arrives, on its own clock, and `MEMORIZED ?when` reads that time back ([ADR-061](docs/adrs/mercury/ADR-061-a-facts-own-times.md) D3). A time you type is a guess at best. A time that describes an *event* — a commit, a push, a run's start — is content: quote it from its source (git, the run's log, a file's mtime) and name the source. The `sky:timestamp`, `dct:date` and `dcterms:created` values older records carry stay as they are: memory vocabulary is research data.

This is not optional. Without provenance, assertions become untraceable noise.

### Triple Hygiene

- **Prefer explicit predicates.** `sky:decidedArchitecture` tells a future reader more than `sky:relatedTo`.
- **Use `rdfs:label` and `rdfs:comment` generously.** Future sessions need context, not just structure.
- **Reuse predicates** when the same relationship appears across sessions. Convergence is a signal.
- **Avoid blank nodes** for anything that matters. Use URIs — they're queryable and referenceable.
- **Named graphs are your friend.** Group related assertions. One graph per session, per topic, or per decision.

---

## Consolidation: The WAL and the Dream

Session graphs accumulate. Over time, knowledge fragments across many sessions. Two mechanisms address this:

### Forced Consolidation (the WAL checkpoint)

Mechanical. Triggered by threshold — when session graph count grows large, or on a schedule. The task is: review unconsolidated session graphs, identify validated knowledge, merge it into topic graphs, note what was noise.

This doesn't require understanding. It requires discipline. Like a WAL checkpoint, it keeps the system from accumulating unbounded cruft.

When triggered, the prompt is simple: *"You have N unconsolidated session graphs. Review and consolidate."*

### Organic Consolidation (the dream)

Spontaneous. During normal work, you query memory and notice that three session graphs all touch the same concept. You naturally synthesize them — not because you were told to, but because the connection is there and useful.

This requires understanding. It produces meaning. Like sleep consolidation in biology, it's where scattered experiences become integrated knowledge.

### The Pattern

```
Session graphs (raw, per-session)
    │
    ├── forced checkpoint ──→ Topic graphs (consolidated, thematic)
    │
    └── organic synthesis ──→ Topic graphs (consolidated, thematic)

Session graphs are preserved as provenance trail.
Topic graphs are the durable knowledge.
```

Don't design the consolidation process in advance. Start by accumulating session graphs. The right consolidation patterns will emerge from observing the actual data.

---

## Shared Knowledge — `docs/knowledge/`

Local Mercury stores don't travel via git. Code does. Without a place for shared knowledge, extraction from local store to repository never happens — not by decision, but by absence of locality.

`docs/knowledge/` provides that locality. It contains Turtle files extracted from local Mercury stores: validated patterns, architectural decisions, emerged vocabulary, lessons learned. These are version-controlled and travel with the repository.

### Structure

```
docs/knowledge/
├── bootstrap.ttl          # Foundational knowledge, loaded into empty stores
├── patterns/              # Validated patterns from real use
├── decisions/             # Architectural decisions and rejections with rationale
└── vocabulary/            # Predicate vocabulary that emerged and stabilized
```

### Bootstrap — First Session with an Empty Store

If `mercury_stats` shows that the store holds nothing (`Held: 0`), load the bootstrap knowledge into its own named
graph. `Quads: 0` alone does not say so: a store in which everything is forgotten has no quads and is not new
([ADR-072](docs/adrs/mercury/ADR-072-what-the-statistics-count.md)).

```sparql
LOAD <file:///{repo_root}/docs/knowledge/bootstrap.ttl> INTO GRAPH <urn:sky-omega:bootstrap>
```

**Always use `INTO GRAPH`.** Without it, the triples land in the default graph. Recall only queries the `GRAPH ?g { … }` union, so it would never see them. If a store was already bootstrapped into the default graph, fix it with `MOVE DEFAULT TO <urn:sky-omega:bootstrap>`.

`{repo_root}` is the absolute path of the directory containing `CLAUDE.md` and `SkyOmega.sln`. The URI takes a different form on each platform:

| Platform | Example URI |
|----------|-------------|
| macOS | `file:///Users/you/src/sky-omega/docs/knowledge/bootstrap.ttl` |
| Linux/WSL | `file:///home/you/src/sky-omega/docs/knowledge/bootstrap.ttl` |
| Windows | `file:///C:/Users/you/src/sky-omega/docs/knowledge/bootstrap.ttl` |

Alternatively, use the CLI tool for direct file loading:

```bash
mercury -a mcp
```
Then in the attached session, run the same `LOAD … INTO GRAPH <urn:sky-omega:bootstrap>` statement.

This provides grounded context: component definitions, EEE methodology as queryable structure, core architectural principles. It is a seed, not a schema.

### Extracting Knowledge to Share

When local consolidation produces knowledge that's general enough to be useful beyond this machine:

1. Extract as Turtle (CONSTRUCT query from topic graph)
2. Place in the appropriate subdirectory
3. Commit with a message that explains what knowledge was extracted and why
4. The commit diff shows knowledge evolution alongside code evolution

**Criteria for extraction:** Is it valid? Is it general? Would a fresh clone benefit from it? Does it conflict with existing shared triples?

See [docs/knowledge/README.md](docs/knowledge/README.md) for full details.

---

## Anti-Patterns

**The data hoarder** — storing everything "just in case." Memory should be curated, not accumulated.

**The amnesiac** — never querying memory at session start. You have persistent memory. Use it.

**The false authority** — writing speculative triples without provenance markers. Every assertion implies confidence.

**The schema astronaut** — spending more time designing the perfect ontology than recording useful knowledge. Let vocabulary emerge from use.

**The context window substitute** — trying to store the entire conversation. Mercury is for distilled meaning, not transcripts.

---

## Querying Patterns

### Before making a decision
```sparql
PREFIX sky: <urn:sky-omega:>
SELECT ?g ?decision ?rationale ?when WHERE {
  GRAPH ?g {
    ?decision a sky:Decision MEMORIZED ?when ;
      sky:about ?topic ;
      sky:rationale ?rationale .
    FILTER(text:match(?topic, "search-term"))
  }
} ORDER BY DESC(?when)
```

> `text:match(?var, "term")` is Mercury's substrate-level full-text search — case-insensitive substring matching, trigram-index-accelerated. Prefer it over `CONTAINS(LCASE(STR(?var)), "term")` when querying labels, comments, or stored literals. The trigram index pre-filters candidates; `CONTAINS` forces a scan. Reserve `CONTAINS` / `REGEX` / `STRSTARTS` for patterns `text:match` doesn't cover (regex, case-sensitive, anchored, multi-pattern boolean combinations). `text:match` expects `(?var, "constant")` shape — other shapes don't trigger the index path.

### Finding what's known about a concept
```sparql
SELECT ?g ?p ?o WHERE {
  GRAPH ?g { <urn:sky-omega:data:some-concept> ?p ?o . }
}
```

Memory lives in named graphs: a query without `GRAPH` reads the default graph, which a memory store leaves empty. Declare every prefix you use; an undeclared prefix is an error (`text:match` needs none).

### Asking about time
```sparql
PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#>
PREFIX xsd: <http://www.w3.org/2001/XMLSchema#>

# What did we memorize in the last week?
SELECT ?g ?s ?label ?when WHERE {
  GRAPH ?g { ?s rdfs:label ?label MEMORIZED ?when SINCE NOW() - "P7D"^^xsd:dayTimeDuration . }
} ORDER BY DESC(?when)

# What have we let go of since the first of November, and when?
SELECT ?g ?s ?p ?o ?when WHERE {
  GRAPH ?g { ?s ?p ?o FORGOTTEN ?when SINCE "2026-11-01"^^xsd:date . }
}
```

A `DELETE` forgets: the triple leaves the default view, and the store keeps the period in which it was remembered. `INCLUDING FORGOTTEN` after a query lets every pattern see forgotten memories too. The rules of the words are in the [SPARQL reference](docs/architecture/technical/sparql-reference.md#memory-time-cognitive-sparql-adr-061).

### Tracing provenance
```sparql
PREFIX sky: <urn:sky-omega:>
PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#>
SELECT ?graph ?agent ?when ?comment WHERE {
  GRAPH ?graph {
    ?session a sky:Session MEMORIZED ?when ;
      sky:agent ?agent ;
      rdfs:comment ?comment .
  }
} ORDER BY DESC(?when)
```

---

## Upgrade notes — Mercury 1.7.73 (ADR-044 literal canonicalization)

Mercury 1.7.73 closes the cross-format literal-escape asymmetry surfaced during the 1.7.72 `GetLexicalForm` fix. SPARQL `INSERT/DELETE DATA`, `INSERT/DELETE WHERE` templates, pattern object positions, FILTER literal arguments, and BIND literal arguments now canonicalize literals to the same wrapped-decoded form Turtle / N-Triples / N-Quads / TriG already store. The motivating shape — `FILTER(?o = "a\"b")` against a Turtle-loaded literal `"a\"b"` — now returns the row instead of zero rows.

**For fresh stores created on 1.7.73 or later:** no action needed. Every literal is interned in canonical form by construction.

**For legacy stores written under 1.7.69 → 1.7.72 with `INSERT DATA` literals containing escape sequences:** those literals are stored verbatim (`\"` preserved as two characters). They remain queryable under 1.7.73 — the 1.7.72 `LastIndexOf` boundary-detection logic handles both verbatim and canonical forms — but verbatim atoms and any new canonical writes coexist as distinct atom IDs for the same logical literal. To converge the store on canonical form:

```bash
mercury export <legacy-store> --format=nt > out.nt
mercury bulk-load <new-store> out.nt
```

The N-Triples writer emits canonical lexical forms; the bulk-load streaming parser produces canonical atoms. Result: a single-form store with no atom duplication. The Reference profile is unaffected (sealed snapshots never see SPARQL UPDATE writes); only Cognitive stores need this attention, and only those that actually ingested escape-containing literals through SPARQL.

See [ADR-044](docs/adrs/mercury/ADR-044-sparql-update-literal-canonicalization.md) for the full rationale, surface analysis, and the four hypotheses (H1-H4) closed by the implementation.

---

## Available Tools

| Tool | Purpose |
|------|---------|
| `mercury_query` | SPARQL SELECT, ASK, CONSTRUCT, DESCRIBE |
| `mercury_update` | SPARQL UPDATE (INSERT, DELETE, LOAD, CLEAR) |
| `mercury_stats` | Store statistics (the quads a query returns now, the entries held beside them, atoms, storage size) |
| `mercury_graphs` | List all named graphs |
| `mercury_store` | Filesystem path of the active store folder |
| `mercury_version` | MCP server version |

**Pruning is not exposed.** Per [ADR-006 — MCP Surface Discipline](docs/adrs/ADR-006-mcp-surface-discipline.md), destructive operations whose effects an AI shouldn't initiate autonomously are CLI-only. To prune a store, a person stops `mercury-mcp`, opens the store with `mercury --store mcp` and runs `:prune` in the REPL. A prune keeps what is remembered, each memory with the time it was memorized, and nothing forgotten (ADR-061 D12). For Reference profile stores (sealed snapshots), pruning is rejected at plan time per [ADR-007 — Sealed Substrate Immutability](docs/adrs/ADR-007-sealed-substrate-immutability.md); to produce a filtered subset, bulk-load source data into a new Reference store with `--exclude-graphs / --exclude-predicates`.

The MCP tools are configured via `.mcp.json` (dev-time) or `mercury-mcp` global tool (production). See [CLAUDE.md](CLAUDE.md) for setup.
