<div align="center">
  <img src="docs/assets/edgar-badge.svg" alt="Edgar" width="200">
</div>

# Sky Omega

*A home for AI & Shared Knowledge*

**Current release: [Sky Omega 1.12.0](CHANGELOG.md)** · **[Six platforms](#platforms)** — macOS, Linux and Windows, on arm64 and x64, the whole test suite run on each in CI · **Mercury convergence** — one SPARQL execution path ([ADR-047](docs/adrs/mercury/ADR-047-default-path-cutover.md)) and one `[110]` expression evaluator ([ADR-049](docs/adrs/mercury/ADR-049-unified-expression-evaluator.md), `BindExpressionEvaluator` deleted; divergence S2 closed) · Mercury substrate production-validated across the 1.7 line · DrHook substrate-independence reached at 1.8.2 (netcoredbg retired), with the lifecycle triad + console-I/O isolation + 22-tool MCP surface landing at 1.8.3, then **debug-state visualization** — a surface-agnostic model published over a Unix-domain socket to human-launched views ([ADR-012](docs/adrs/drhook/ADR-012-debug-state-surfaces.md) Phases 1–2, dogfooded end-to-end) at 1.8.9 · **three paired Mercury measurements** on the same substrate generation:
- [cycle 10 Phase 3 r4](docs/validations/cycle10-phase3-r4-21b-2026-05-12.md) — **21.3 B full** Wikidata, 23 h 57 m end-to-end (2026-05-13)
- [truthy r1](docs/validations/truthy-r1-2026-05-14.md) — **8.17 B truthy** Wikidata, 14 h 13 m end-to-end (2026-05-14)
- [WGPB step C](docs/validations/wgpb-step-c-2026-05-16.md) — **~150 M 2018 reduced-truthy** Wikidata, 4 m 30 s end-to-end + **849/850 WGPB queries in 4 m 43 s** (2026-05-16)

Truthy is the apples-to-apples companion vs published WDBench / QLever / Virtuoso numbers. WGPB enables comparison vs MillenniumDB's published systematic-graph-pattern benchmarks. **Cumulative discipline: 0 substrate failures across 8,564 unique query × substrate executions** (cycle 8 + cycle 9 + cycle 10 r4 + truthy r1 + WGPB step C). Note Mercury Reference includes a built-in full-text trigram index — like-for-like vs systems without text indexes: **15 h 26 m / 6 h 49 m / n/a** (trigram is a +8 h 30 m / +7 h 24 m / ~negligible feature cost that buys SPARQL `text:match` out of the box).

Your AI assistants are brilliant and homeless. Every conversation starts from nothing. Every insight evaporates when the window closes. They can reason, but they can't remember. They can help, but they can't grow.

Sky Omega gives them a place to stay.

Not a platform. Not a cloud service. A home — on your machine, under your control, queryable by any agent you trust. What your AI learns today, it knows tomorrow. What it knows on your laptop, it can share with your team through the tools you already use.

**Whose home?**

Yours. The AI lives there. You hold the keys. The knowledge it accumulates is stored locally in open standards — RDF triples, queryable via SPARQL, portable as Turtle files. No vendor lock-in. No proprietary memory systems. No platform deciding what your AI remembers or forgets.

Switch models. Switch providers. The knowledge stays.

**What grows there?**

Understanding. Not conversation logs — *structured meaning*. Decisions and why they were made. Patterns that work and approaches that failed. The vocabulary your project actually uses. The constraints that took three sessions to discover. All of it queryable, traceable, version-controlled.

Code travels via git. Now knowledge does too.

**Why now?**

For fifteen years, RDF was the right answer to a question nobody was asking. Structured knowledge representation needed an interface layer — something that could read, write, and reason over triples naturally. LLMs are that interface. They were the missing piece.

Sky Omega is what becomes possible when you stop building better travelers and start building them a home.

---

> **Measurements on v1.7 — Three paired measurements: cycle 10 Phase 3 r4 + truthy r1 + WGPB step C complete. Substrate at 23 h 57 m / 14 h 13 m / 4 m 30 s end-to-end at 21.3 B full / 8.17 B truthy / ~150 M WGPB-filtered** (with full-text trigram index). Like-for-like (no trigram, comparing vs published QLever / Virtuoso / WDBench / MillenniumDB numbers): **15 h 26 m / 6 h 49 m / 4 m 30 s**. WGPB queries: 849/850 in 4 m 43 s (99.88 % completion, 0 timeouts).
> Four measured 21.3 B Wikidata production runs across the trajectory; substrate now **3.5× faster** than its first incarnation, all on a single laptop, BCL-only .NET.
>
> **Cumulative trajectory** *(measured-vs-measured, four completed full-Wikidata runs)*
> - **Phase 6** *(2026-04-25, 1.7 pre-Sorted)* — 85 h end-to-end. First successful 21.3 B Reference end-to-end on a single M5 Max.
> - **Cycle 8** *(2026-05-06, 1.7)* — 46 h with intervention. ADR-034 SortedAtomStore for Reference closed Phase 1; algorithmic switch from Hash → Sorted atom store; ~42 % atoms.atoms reduction via prefix compression; cleanup-class FD fixes.
> - **Cycle 9** *(2026-05-09, 1.7)* — 35 h 35 m clean. ADR-037 pipelined spill (parser 14 h 15 m → 9 h 18 m, *measured*); cleanup hook (3.96 TB reclaimed at end-of-merge, manual intervention requirement eliminated).
> - **Cycle 10 r4** *(2026-05-13, 1.7)* — **23 h 57 m clean**. ADR-038 merge-phase read-side (prefix-compress intermediate chunks + frontier readahead + sidecar offset table); ADR-039 BBHash MPHF over sealed atom set with `MaxLevels`=40 + dense final-level fallback; MPHF instrumentation surface (per-level events + dense-fallback + start/complete summary); listener wire-through fix at `QuadStore.RebuildMphf`.
> - **Truthy r1** *(2026-05-14, 1.7)* — **14 h 13 m** end-to-end on the same substrate. 8,171,214,990 truthy-Wikidata triples (vs full's 21.3 B). Apples-to-apples companion to cycle 10 r4 for comparison vs published WDBench / QLever / Virtuoso numbers. Key finding: trigram entries 90.7 % of full at 38.3 % triple-count ratio = ~2.4× more literal-density per triple in truthy → trigram-phase prediction needs literal-volume scaling, not triple-count scaling (dump-date confounder noted in the [validation doc](docs/validations/truthy-r1-2026-05-14.md)).
> - **WGPB step C** *(2026-05-16, 1.7)* — **4 m 30 s** end-to-end on a 2018 reduced-truthy Wikidata substrate (~150 M triples). MillenniumDB's Wikidata Graph Pattern Benchmark: **849/850 queries completed in 4 m 43 s** (99.88 %, 0 timeouts; 1 query rejected as malformed source SPARQL — Mercury's parser correctly identifying real defects in published benchmark data). Aggregate p50 53 ms, p95 1.8 s, p99 4.3 s. Apples-to-apples vs published MillenniumDB / Virtuoso / Blazegraph WGPB numbers. See [validation doc](docs/validations/wgpb-step-c-2026-05-16.md).
> - Cumulative: **85 h → 24 h, −71.8 %** wall-clock reduction across the substrate's evolution.
>
> **Cycle 10 r4 — production validation of ADR-038 + ADR-039 + MPHF instrumentation** *(2026-05-13)*
> - 21,316,531,403 triples ingested from **full** Wikidata (`latest-all.ttl.bz2`) + sealed in **23 h 56 m 50 s end-to-end** (parse 9 h 17 m + merge 2 h 41 m + MPHF 54 m 29 s + GSPO drain ~1 h 38 m + GPOS rebuild 55 m 27 s + Trigram rebuild 8 h 30 m 30 s)
> - *Dataset note: every Mercury measurement runs against full Wikidata, not the truthy subset (`latest-truthy.nt.bz2`) that most published QLever/Virtuoso/WDBench numbers use. Truthy is ~1.5–1.8× smaller and excludes statement-level qualifiers, references, and sitelinks. See [the comparison-plane memo](docs/memos/2026-04-30-latent-assumptions-from-qlever-comparison.md) for the honest-comparison framing.*
> - **MPHF construction characterized at production scale (4.005 B atoms):** 25 levels, 0 dense fallback engaged, placement_ratio held at **0.6065** across all levels — exact match to BBHash theoretical `1 − e^(−1/γ)` for γ=2.0. Total 54 m 29 s, within 1 % of the cycle 10 plan's "+~55 min MPHF" budget.
> - Substrate output identity: 4,005,235,528 atoms, 17,029,283,265 GPOS entries, 7,472,855,623 trigram entries — bit-for-bit identical to cycle 9's measurements (same input, deterministic substrate). MPHF surface is purely additive: 1.75 GB `atoms.mphf` blob + 16.0 GB `atoms.idx` translation table.
> - FD trajectory peaked at 8,325 during trigram rebuild (8,192 simultaneously-open chunks) vs the launchd ~10K effective ceiling = 17 % headroom held for 8 h+. *Initial framing as `ExternalSorter` pool-bypass retracted 2026-05-16 as false alarm — code review confirms the pool IS engaged on the trigram-drain path via `ExternalSorter.ChunkReader.RefillBuffer → _pool.Get(_path)`; 8,192 was the pool running at its 8K cap with LRU eviction as designed. Eviction-overhead concern tracked in [`docs/limits/trigram-drain-cap-eviction.md`](docs/limits/trigram-drain-cap-eviction.md).*
>
> **Substrate components shipped** *(cumulative)*
> - **ADR-034** SortedAtomStore for Reference — *Completed* (1.7)
> - **ADR-035** Phase 7a metrics infrastructure — *Completed*
> - **ADR-036** BCL-only bz2 streaming decompression — *Completed*
> - **ADR-037** Pipelined spill in `SortedAtomBulkBuilder` — *Completed* (1.7, production-validated cycle 9)
> - **ADR-038** Merge-phase read-side optimization — *Completed* (1.7, production-validated cycle 10 r4)
> - **ADR-039** MPHF over sealed atom set — *Completed* (1.7, production-validated cycle 10 r4)
> - *Reference-profile measurements per [ADR-008](docs/adrs/ADR-008-workload-profiles-and-validation-attribution.md). They do not measure the Cognitive profile that Mercury's semantic memory runs on: its durability, temporal queries and query latency. What validates Cognitive, and what does not, is in [docs/limits/cognitive-profile-validation-drought.md](docs/limits/cognitive-profile-validation-drought.md#evidence-at-1839-2026-10-30).*
>
> **Read more**
> - [21.3 Billion Triples on a Laptop, in .NET](docs/articles/2026-04-26-21b-wikidata-on-a-laptop.md) — the Phase 6 article
> - [What Compounds](docs/articles/2026-04-28-what-compounds.md) — Sky Omega's first four months, the recipe
> - [Cycle 10 Phase 3 r4 production validation](docs/validations/cycle10-phase3-r4-21b-2026-05-12.md) — most recent measurement (1.7)
> - [Cycle 9 21.3 B production validation](docs/validations/adr-037-cycle9-21b-2026-05-09.md) — the comparison baseline
> - [CHANGELOG.md](CHANGELOG.md) · [Roadmap](docs/roadmap/production-hardening-1.8.md) · [Validations](docs/validations/) · [Limits register](docs/limits/)

**If you're an AI assistant, start with [AI.md](AI.md).**

---

## Quick Start

```bash
git clone --recurse-submodules <repo-url> && cd sky-omega
dotnet build SkyOmega.sln
dotnet test
./tools/install-tools.sh      # macOS/Linux; on Windows: .\tools\install-tools.ps1
mercury -m                    # Start an in-memory session — REPL + SPARQL HTTP endpoint at http://localhost:3031/sparql
mercury <store> --bulk-load data.ttl.bz2  # Bulk-load Turtle (or .nt, .nq, .trig, .rdf, .jsonld; .bz2 / plain)
```

> **Only want the tools?** A release installs without the code:
> [Installing a Release](docs/tutorials/installation-and-tools.md#installing-a-release).

> **On Linux?** Install .NET from Microsoft (`dotnet-install.sh`), not from the
> distribution's packages. Ubuntu's build crashes intermittently with
> `Internal CLR error. (0x80131506)`. See the
> [Linux .NET runbook](docs/operations/runbook-linux-dotnet-runtime.md).

> **Already cloned without submodules?** Run `./tools/update-submodules.sh` (on Windows,
> `.\tools\update-submodules.ps1`) to fetch the W3C conformance test data needed by `dotnet test`.

New here? Follow the **[Getting Started tutorial](docs/tutorials/getting-started.md)**.

Want to give Claude persistent memory? See **[Mercury MCP tutorial](docs/tutorials/mercury-mcp.md)**.

---

## Platforms

Sky Omega supports six platforms: macOS, Linux and Windows, each on arm64 and x64. GitHub Actions runs the whole test
suite on all six on every push (`.github/workflows/test.yml`), including the DrHook integration tests, which launch and
debug real .NET processes. Four of the platforms also run on our own machines; Windows x64 and macOS x64 are tested
only in CI.

| Platform | GitHub Actions runner | Our machines |
|----------|-----------------------|--------------|
| macOS arm64 | `macos-latest` | omega |
| macOS x64 | `macos-26-intel` | — |
| Linux x64 | `ubuntu-24.04` | zbook, elite |
| Linux arm64 | `ubuntu-24.04-arm` | omega-ubuntu |
| Windows x64 | `windows-latest` | — |
| Windows arm64 | `windows-11-arm` | omega-windows |

At 1.8.39 (2026-10-30) five of the six runners pass all 6,660 tests. On macOS arm64 one DrHook integration test timed
out: on the GitHub macOS runners, a DrHook test that debugs a VSTest test host has timed out in two of the last four
runs, on arm64 and on x64. It is under investigation
([ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md), Phase 8 note).

At 1.8.37 (2026-10-30) the whole suite passed on four of our five machines, 6,605 tests on each, none failed; elite
went off the network during its run.

| Machine | OS | Architecture | Hardware |
|---------|----|--------------|----------|
| omega | macOS 27 | arm64 | Apple M5 Max, 18 cores, 128 GB |
| zbook | Ubuntu 26.04 | x64 | Intel Core i7-6700HQ (2015), 4 cores, 60 GB |
| elite | Ubuntu 26.04 | x64 | AMD Athlon II X4 640 (2010), 4 cores, 15 GB |
| omega-ubuntu | Ubuntu 26.04 | arm64 | Virtual machine on omega, 4 cores, 7.2 GB |
| omega-windows | Windows 11 | arm64 | Virtual machine on omega, 4 cores, 8 GB |

A check on one of these machines runs on a commit, never on a patch copied to it; see the
[test machines runbook](docs/operations/runbook-test-machines.md).

Each platform skips the tests of other platforms' features. The skips and their reasons, the .NET versions and each
run's time are in [STATISTICS.md](STATISTICS.md#test-runs-by-platform). Not tested yet: Linux distributions other
than Ubuntu.

Mercury's core has no package dependencies, and DrHook loads Microsoft's debugging shim (`libdbgshim`) for the
platform it runs on. The stores are in each platform's data directory:

| Platform | Stores |
|----------|--------|
| macOS | `~/Library/SkyOmega/stores/` |
| Linux | `$XDG_DATA_HOME/SkyOmega/stores/`, or `~/.local/share/SkyOmega/stores/` when it is not set |
| Windows | `%LOCALAPPDATA%\SkyOmega\stores\` |

The first run on each new platform, and the fixes it called for, are in releases [1.8.13](docs/releases/1.8.13.md)
to [1.8.21](docs/releases/1.8.21.md).

---

## Related Repositories

- **[sky-omega-public](https://github.com/bemafred/sky-omega-public)** — Conceptual documentation, EEE methodology, architectural narratives
- **[grammar-meta-standard](https://github.com/canyala/grammar-meta-standard)** — EBNF grammars enabling grammar-aware reasoning

---

## 📖 Documentation Guide

| Document                              | Purpose                                          |
|---------------------------------------|--------------------------------------------------|
| [AI.md](AI.md)                        | **Start here if you're an AI assistant**         |
| [CLAUDE.md](CLAUDE.md)                | Operational guidance for AI-assisted development |
| [MERCURY.md](MERCURY.md)              | Semantic memory discipline — when, why, how      |
| [DRHOOK.md](DRHOOK.md)                | Runtime observation with DrHook — debug workflow, MCP tools, running tests |
| [STATISTICS.md](STATISTICS.md)        | Codebase metrics, conformance, test runs by platform |
| [Getting Started](docs/tutorials/getting-started.md) | 30-minute onboarding tutorial           |
| [Mercury CLI](docs/tutorials/mercury-cli.md) | CLI REPL deep dive                        |
| [Mercury MCP](docs/tutorials/mercury-mcp.md) | Claude integration and persistent memory  |
| [API Reference](docs/api/api-usage.md) | Detailed code examples for all APIs             |
| [The Collected Poems of Kjell Silverstein](docs/poetry/kjell-silverstein-collected.md) | Sky Omega explained without a single line of code |

---

## 💠 Project Purpose

**Mercury** is a complete SPARQL 1.1 engine with zero external runtime dependencies (BCL-only core) and zero-GC hot paths. It passes all 993 tests of the W3C RDF 1.1 format suites and 208 of the 351 RDF 1.2 format tests (the other 143 test RDF 1.2 features it does not read yet), all 510 SPARQL 1.1 tests it runs, and the 462 JSON-LD 1.1 toRdf tests that apply to it; 6 of the 484 SPARQL 1.0 tests are known failures ([Standards Coverage](#-standards-coverage)). It gives AI assistants persistent, queryable memory on your machine — what your AI learns today, it knows tomorrow.

> *Scope of "BCL-only": Mercury core (`src/Mercury/`) and its 28-public-type embeddable surface have no `PackageReference` entries. Adjacent surfaces — `Mercury.Mcp` (depends on `ModelContextProtocol`), `DrHook.Engine` (admitted: `Microsoft.Diagnostics.NETCore.Client` managed + `Microsoft.Diagnostics.DbgShim.<rid>` native per-RID + `Microsoft.Diagnostics.Tracing.TraceEvent` for EventPipe parsing + `Microsoft.CodeAnalysis.CSharp` (Roslyn) for breakpoint-condition and logpoint expressions, all per ADR-009; **netcoredbg retired at 1.8.2**) — package the substrate for tooling and runtime observation. The substrate-independence claim applies to the core; the tooling layer is honest about its dependencies.*

The broader Sky Omega vision is a **stand-alone cognitive agent** built on this foundation, combining:

- **Structured memory** via a temporal RDF knowledge substrate (Mercury — built)
- **Grammar-driven reasoning** (syntax, behavior, and intent grammars)
- **Local LLM inference** (Minerva — BCL-only, in development)
- **Explainable, traceable logic** — a foundation for hybrid AGI

---

## 🌐 Standards Coverage

Mercury is a full SPARQL 1.1 + RDF stack. Every standard listed below is implemented in BCL-only C#, validated against the W3C conformance test suite, and exposed via CLI, HTTP endpoint, and embeddable .NET API.

### RDF formats (parse + write, streaming, zero-GC)

| Format | W3C tests passing | Use |
|---|---|---|
| **Turtle** | 376/422 (46 RDF 1.2 known failures) | Human-friendly, prefix support, the de-facto interchange format |
| **TriG** | 373/421 (48 RDF 1.2 known failures) | Turtle with named graphs |
| **N-Triples** | 135/145 (10 RDF 1.2 known failures) | Line-oriented, the Wikidata dump format |
| **N-Quads** | 150/159 (9 RDF 1.2 known failures) | N-Triples with named graphs |
| **RDF/XML** | 167/197 (30 RDF 1.2 known failures) | Legacy interop, still required by many vocabularies |
| **JSON-LD 1.1** | 462/468 (6 do not apply) | JSON-native RDF for web/API surfaces |

The counts for the five RDF formats are of the W3C RDF 1.2 and RDF 1.1 test suites; every RDF 1.1 test passes (993).
The 143 known failures test RDF 1.2 features Mercury does not read yet: triple terms outside Turtle, reified triples,
annotations, `VERSION`, and RDF/XML's base direction
([ADR-059](docs/adrs/mercury/ADR-059-every-w3c-test-runs.md)). The N-Triples and N-Quads counts include the
canonical-form tests, which check the writers' output. Of the JSON-LD tests, 5 are for
JSON-LD 1.0 processors (their 1.1 versions run) and 1 needs generalized RDF, an optional feature.

### SPARQL

| Spec | W3C tests passing |
|---|---|
| **SPARQL 1.1 Query** (SELECT, ASK, CONSTRUCT, DESCRIBE, all aggregates, property paths) | evaluation 247/247, syntax 106/106 (100%) |
| **SPARQL 1.1 Update** (INSERT, DELETE, LOAD, CLEAR, CREATE, DROP, COPY, MOVE, ADD) | evaluation 94/94, syntax 63/63 (100%) |
| **SPARQL 1.0 Query** | evaluation 282/285, syntax 196/199 (6 known failures) |
| **SPARQL 1.1 Federated Query** (SERVICE clause, remote endpoints) | implemented; the W3C SERVICE tests need network access and are not run |

The 6 SPARQL 1.0 known failures: 3 of term identity, where a simple literal and its `xsd:string` form are stored as
two terms and a pattern constant matches a language tag by case
([ADR-053](docs/adrs/mercury/ADR-053-one-rdf-term-one-atom.md)), and 3 malformed expressions the parser accepts
([ADR-057](docs/adrs/mercury/ADR-057-expression-read-once.md)). Each is listed with its cause in
[STATISTICS.md](STATISTICS.md#w3c-conformance).

### Protocols & surfaces

- **SPARQL Protocol over HTTP** — `mercury` CLI ships with a built-in HTTP endpoint at `http://localhost:3031/sparql`. Standard query/update content negotiation, JSON/XML/CSV/TSV result serialization. Use `SERVICE <http://localhost:3030/sparql>`, the default store's server, to federate across local Mercury instances.
- **W3C Solid Protocol server** (`Mercury.Solid`) — WAC + ACP access control, N3 Patch updates, full HTTP handlers.
- **Model Context Protocol (MCP)** — `mercury-mcp` exposes Mercury as a Claude semantic-memory tool with persistent store survival across sessions. One server per Cognitive store: `mercury-mcp` serves the default store, and `mercury-mcp --store <name> -p <port>` another individual's, side by side ([ADR-068](docs/adrs/mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md)).

### Memory time: Cognitive SPARQL (beyond W3C, **Cognitive profile only**)

- **Two times per memory**, set by the store's own clock: when a quad was memorized (`INSERT`) and when it was forgotten (`DELETE`). A delete keeps the period it ends, so nothing remembered is lost ([ADR-061](docs/adrs/mercury/ADR-061-a-facts-own-times.md)).
- `MEMORIZED` and `FORGOTTEN` after a triple pattern bind and select those times, with `SINCE` and `BEFORE`; `INCLUDING FORGOTTEN` after the query makes every pattern match forgotten memories too. A standard SPARQL 1.1 query means what it meant.
- When something happened in the world is content: a triple, with its source. See [Memory Time in Mercury](docs/architecture/technical/temporal-rdf.md).
- *The Graph, Reference and Minimal profiles keep no times by design; the words are an error there. See [ADR-008](docs/adrs/ADR-008-workload-profiles-and-validation-attribution.md) for the workload-profile distinction.*

---

## Verifiable Facts

| Claim                            | Evidence              | Command to Verify                            |
|----------------------------------|-----------------------|----------------------------------------------|
| 100% W3C SPARQL 1.1 query evaluation | 529 passing of 532: the 247 SPARQL 1.1 tests and 282 of the 285 SPARQL 1.0 tests; the 3 skipped are SPARQL 1.0 known failures | `dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~Sparql11_QueryEval"` |
| 100% W3C SPARQL 1.1 Update       | 94 passing tests      | `dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~Sparql11_UpdateEval"` |
| 100% W3C SPARQL 1.1 query syntax | 302 passing of 305: the 106 SPARQL 1.1 tests and 196 of the 199 SPARQL 1.0 tests; the 3 skipped are SPARQL 1.0 known failures | `dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~Sparql11_PositiveSyntax\|FullyQualifiedName~Sparql11_NegativeSyntax"` |
| 100% W3C Turtle / TriG / N-Triples / N-Quads / RDF-XML, RDF 1.1 tests | 1,201 passing of 1,344 in the RDF 1.2 and RDF 1.1 suites, every RDF 1.1 test among them; the 143 skipped are RDF 1.2 known failures | `dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~TurtleConformanceTests\|FullyQualifiedName~TriGConformanceTests\|FullyQualifiedName~NTriplesConformanceTests\|FullyQualifiedName~NQuadsConformanceTests\|FullyQualifiedName~RdfXmlConformanceTests"` |
| 100% W3C JSON-LD 1.1 toRdf, of the tests that apply | 462 passing; the 6 skipped do not apply (JSON-LD 1.0 processors, generalized RDF) | `dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~JsonLdConformanceTests"` |
| SPARQL HTTP endpoint             | `mercury` CLI         | `mercury -m` then visit `http://localhost:3031/sparql` |
| Zero external runtime deps       | Mercury.csproj        | `grep PackageReference src/Mercury/*.csproj` |
| 6,285 Mercury tests passing      | 156 skipped on macOS: the 149 W3C known failures, the 6 JSON-LD tests that do not apply, and 1 test that needs a disk with less than 1 TB free | `dotnet test --project tests/Mercury.Tests` |
| Six platforms                    | 6,660 tests on each GitHub Actions runner at 1.8.39, 0 failed on macOS x64, Linux x64 and arm64, and Windows x64 and arm64; on macOS arm64, 1 DrHook test timed out ([Platforms](#platforms)) | `dotnet test` on each, and the GitHub Actions workflow |
| AI-assisted development          | Git history           | `git log --oneline \| grep "Co-Authored-By"` |
| Development velocity             | ~255K lines           | See [STATISTICS.md](STATISTICS.md)           |

---

## 🏛️ Project Evolution & Methodology

[Sky Omega - On Emergence, Epistemics, and the Patience Required to Build What Matters](docs/architecture/narratives/sky-omega-convergence.md)

---

## 🧠 What's Built

Everything below has code in `src/` and tests; Mercury also has benchmarks. Line counts are from
[STATISTICS.md](STATISTICS.md), measured at 1.8.37.

| Component              | Description                                                                                |
|------------------------|--------------------------------------------------------------------------------------------|
| **Mercury**            | Temporal RDF substrate — 66,873 lines in the core library, BCL-only. SPARQL 1.1 Query + Update + Syntax (every W3C SPARQL 1.1 test it runs passes). RDF parsing/writing for Turtle, TriG, N-Triples, N-Quads, RDF/XML, JSON-LD. Built-in SPARQL HTTP endpoint (`http://localhost:3031/sparql`) with standard content negotiation. Four storage profiles per the no-behavior-flags rule (ADR-029, closed 1.7): Cognitive (bitemporal, versioned), Graph (each fact's states numbered, no time, ADR-064), Reference (one bulk load, then sealed; Wikidata-shaped), Minimal (Graph with one index and no named graphs). Bitemporal extensions for time-travel queries. Zero-GC hot paths. |
| **Mercury.Solid**      | W3C Solid Protocol server — WAC + ACP access control, N3 Patch updates, full HTTP surface |
| **Mercury.Pruning**    | Dual-instance pruning with copy-and-switch pattern                                         |
| **Mercury MCP**        | Claude integration with persistent semantic memory, one server per store                   |
| **Mercury CLI**        | Interactive REPL with persistent store, global tool install                                 |
| **mercuryd**           | One store served until it is stopped, as a service: SPARQL over HTTP and the REPL at the store's attach socket, for a store shared over the tailnet ([ADR-065](docs/adrs/mercury/ADR-065-mercuryd.md); on Linux a systemd unit, [runbook](docs/operations/runbook-mercuryd-linux.md)) |
| **DrHook.Engine**      | Runtime observation substrate — BCL + P/Invoke + source-gen COM, 10,233 lines. ICorDebug via per-RID `libdbgshim`; EventPipe for process listing + thread/stack snapshots; `Transport/` publishes the unified debug-state model over a Unix-domain socket (ADR-012 Phase 2). Substrate-independence reached at 1.8.2 (netcoredbg retired). PoC probes 02–66 and 99 dated findings validate each capability, first on macOS/arm64; it has run on Linux since 1.8.13 and on Windows since 1.8.19 ([Platforms](#platforms)). Production-suitability sequenced under [ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) (Accepted). |
| **DrHook MCP**         | MCP server for .NET runtime inspection (peer to Mercury MCP) — 26 tools backed by DrHook.Engine: session lifecycle (launch / attach / stop / detach / kill), execution control (continue / pause / step over / into / out), breakpoints (source / function / exception with subclass filtering + condition / hit-count / logpoint, list / remove / clear), `locals` and `expand` (one level of an object or array at a time), `processes`, `snapshot`, `snapshot_image` (the debug state as a PNG), `capture_visual` (a GUI debuggee's own window as a PNG, with nothing added to the target), and console / log / anomaly drains. Tool names follow IDE-debugger convention ([ADR-010](docs/adrs/drhook/ADR-010-mcp-tool-surface-redesign.md)); every state-changing or state-reading tool takes a `hypothesis`. |
| **DrHook Viz**         | Debug-state **visualization** ([ADR-012](docs/adrs/drhook/ADR-012-debug-state-surfaces.md) Phases 1–4) — a surface-agnostic model the engine publishes over a Unix-domain socket to human-launched views, layered like Mercury's `Abstractions ← Tool ← Cli`: **DrHook.Wire** (108 lines, zero-dependency NDJSON protocol contract), **DrHook.Viz** (770 lines, BCL-only client library — `DebugStateClient` + model + `IDebugStateView`), **DrHook.Viz.Console** (71 lines, `drhook-viz-console` — the first console view, and the first proper DrHook debuggee), **DrHook.Viz.Tui** (399 lines, `drhook-viz-tui` — the full-screen dashboard: stack, source, locals, breakpoints, braid, console, anomalies). A view connects mid-session and renders live (snapshot-on-connect + delta stream); killing it never affects the LLM-owned debug session. |
| **DrHook.Capture**     | Saves a debug session's state stream, the `(hypothesis, observation)` braid included, to a Mercury store — 199 lines |

## 🔭 Architectural Vision

The agent architecture that Mercury and DrHook are being built to support. The **Sky Omega 1.8** line opens the cognitive-layers entry point per the amended [version-line model](docs/roadmap/production-hardening-1.8.md) (2026-04-26); in practice the early 1.8.x releases (1.8.1 → 1.8.3) first completed DrHook's substrate-independence and lifecycle hardening, so the cognitive layers below begin landing later in the 1.8.x line.

| Component                      | Role                                                                                        |
|--------------------------------|---------------------------------------------------------------------------------------------|
| **Sky**                        | Language layer — pruned reasoning, reflection, and short-term memory                        |
| **James**                      | Cognitive orchestration — tail recursive orchestration loop                                 |
| **Lucy**                       | Long-term memory — epistemic and semantic, queryable, precise (powered by Mercury)          |
| **Mira**                       | Integration layer — expression and sensory capabilities, UX/UI                              |
| **Minerva**                    | LLM inference substrate — BCL-only, zero-GC, local-first                                   |
| **Behavior & Intent Grammars** | Define what Sky *knows*, *intends*, and *verifies*                                          |


---

## 🧬 Design Principles

- **Intent before implementation**
- **Transparency before complexity**
- **Semantics before scale**
- **Recursion as structure**
- **Code as a mirror of cognition**

---

## 🗂️ Navigating the Codebase

Modern IDEs (Visual Studio, Rider, VS Code) offer two views of this repository:

| View | What you see | Best for |
|------|--------------|----------|
| **Solution View** | Virtual folders from `SkyOmega.sln` | Browsing by component (Mercury ADRs under Mercury, etc.) |
| **Filesystem View** | Actual directory structure | Finding files by path, understanding repository layout |

Both are valid. The solution file organizes content logically for architects and developers, while the filesystem maintains consistent paths for documentation links.


