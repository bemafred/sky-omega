> 📖 **New here?** Read [AI.md](AI.md) first for project context.

# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build Commands

> **Linux: use Microsoft's .NET build, not the distro package.** Ubuntu's `dotnet-runtime-10.0` links the system `libunwind` and intermittently kills builds, test hosts and services with `Internal CLR error. (0x80131506)`. Install with `dotnet-install.sh`, and set both `PATH` and `DOTNET_ROOT`: the global tools, MCP servers and test executables pick their runtime from `DOTNET_ROOT`. Check with `ldd <runtime>/libcoreclr.so | grep unwind`, which must print nothing. See the [Linux .NET runbook](docs/operations/runbook-linux-dotnet-runtime.md).

> **Test machines get commits, never patches.** Before running anything on zbook, elite, omega-ubuntu or omega-windows, look at its checkout (`git status -sb`). Run a check on a named commit: fetch origin, or carry unpushed commits as a `git bundle`, and check out the hash; prefer a separate clone in the machine's scratch directory. Never `git apply` a patch there. See the [test machines runbook](docs/operations/runbook-test-machines.md).

```bash
# Initialize submodules (W3C test data — required for dotnet test)
./tools/update-submodules.sh   # or .\tools\update-submodules.ps1

# Keep submodules in sync on every pull (once per clone). A plain `git pull` moves the
# pinned commit but not the checkout, so tests run on stale W3C data and `git status`
# shows "(new commits)". If you see that, run update-submodules.sh.
git config submodule.recurse true

# "(new commits)" can also mean the checkout moved PAST the pin (an IDE's update of every
# repository pulls the submodule); update-submodules.sh resets that too. The pin is the W3C
# data every instance and CI runs against: it moves only in a commit that runs the W3C suite
# against the new data (ADR-059 D6). tools/check-w3c-upstream.sh shows how far upstream has moved
# (--run also runs the W3C suite against it); a weekly workflow runs it too.

# Build entire solution
dotnet build SkyOmega.sln

# Build specific project
dotnet build src/Mercury/Mercury.csproj

# Release build (enables optimizations)
dotnet build -c Release

# Run tests (Microsoft.Testing.Platform — xunit.v3 / MSTest.Sdk)
dotnet test

# Run one project
dotnet test --project tests/Mercury.Tests

# Run specific test (name the project: under MTP a project matching zero tests exits 8 and fails the run)
dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~BasicSelect"

# Run benchmarks (BenchmarkDotNet)
dotnet run --project benchmarks/Mercury.Benchmarks -c Release

# Run specific benchmark class
dotnet run --project benchmarks/Mercury.Benchmarks -c Release -- --filter "*Storage*"

# List available benchmarks
dotnet run --project benchmarks/Mercury.Benchmarks -c Release -- --list

# Run examples
dotnet run --project examples/Mercury.Examples
dotnet run --project examples/Mercury.Examples -- storage
dotnet run --project examples/Mercury.Examples -- temporal
dotnet run --project examples/Mercury.Examples -- demo
```

## File-Based Apps (.NET 10)

For throwaway scripts, one-off debugging, test data generation, or quick repro cases, use file-based apps instead of creating a full project. Write a single `.cs` file and run it directly:

```csharp
#!/usr/bin/env -S dotnet
#:project ../src/Mercury/Mercury.csproj

// your code here
```

```bash
chmod +x script.cs
./script.cs          # or: dotnet script.cs
```

Use `#:package Name@version` for NuGet references, `#:project path` for project references, `#:sdk Microsoft.NET.Sdk.Web` for web apps. Do not add file-based scripts to the solution — they are standalone by design.

## Global Tools

Sky Omega tools are packaged as .NET global tools for use from any directory.

```bash
# Install all tools from local source
./tools/install-tools.sh

# Or a release or prerelease from GitHub, without a build (ADR-012); a copy of the script alone will do
./tools/install-tools.sh 1.13.0

# Or install individually from local nupkg
dotnet pack SkyOmega.sln -c Release -o ./nupkg
dotnet tool install -g SkyOmega.Mercury.Mcp --prerelease --source ./nupkg
```

| Command | Description |
|---------|-------------|
| `mercury` | SPARQL CLI with persistent store at `<stores>/cli/` |
| `mercury-mcp` | MCP server for Claude with persistent store at `<stores>/mcp/`, or `--store <name>` for another individual's store, on a port of its own ([ADR-068](docs/adrs/mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md)); `mercury --attach` reaches the default store's server, `--attach --store <name>` another's |
| `mercuryd` | One store served until it is stopped, as a service: SPARQL over HTTP on port 3032 and the REPL at the store's attach socket ([ADR-065](docs/adrs/mercury/ADR-065-mercuryd.md)); `mercury --attach --store <name>` attaches to it. On Linux it runs as a systemd unit ([runbook](docs/operations/runbook-mercuryd-linux.md)). With `--certificate` and `--certificate-key` it serves HTTPS and no HTTP, and so do `mercury` and `mercury-mcp` ([ADR-070](docs/adrs/mercury/ADR-070-mercurys-own-http-server.md) D9) |
| `mercury-sparql` | SPARQL query engine demo |
| `mercury-turtle` | Turtle parser demo |
| `drhook-mcp` | MCP server for .NET runtime inspection (EventPipe + ICorDebug via `DrHook.Engine`, BCL + P/Invoke + per-RID `libdbgshim`); each session runs in a debugger worker, `drhook-worker`, carried in `worker/` beside it |
| `drhook-viz-tui` | Full-screen dashboard of the live debug session, for a human; waits for a session and for the next one |
| `drhook-viz-console` | The live debug session as a text tail; `--follow` waits for a session and for the next one |

All tools support `-v`/`--version`.

`mercury` and `mercury-mcp` keep a log at `<stores>/<name>/mercury.log` (`<stores>/mcp/mercury.log` for the MCP server): each run's start and stop, each store opened, each time a store applied its log again, and every warning and error a store reported, with the stack of an internal error. Read it after a failure. It is bounded: 4 MB, with one older file `mercury.log.1`.

`<stores>` is resolved per platform by `MercuryPaths.Store` (`src/Mercury.Runtime/IO/MercuryPaths.cs`):

| Platform | `<stores>` |
|----------|------------|
| macOS | `~/Library/SkyOmega/stores/` |
| Linux/WSL | `$XDG_DATA_HOME/SkyOmega/stores/`, i.e. `~/.local/share/SkyOmega/stores/` when `XDG_DATA_HOME` is unset |
| Windows | `%LOCALAPPDATA%\SkyOmega\stores\` |

### MCP Integration

**Mercury** runs from the **global Release tool** (`mercury-mcp`) by default — substrate hardening closed at 1.7.69, so version skew is no longer the dev-iteration concern it was during the cycle 8 → cycle 10 arc. **DrHook** still runs from the **local source build** (`dotnet run --project src/DrHook.Mcp`) because the DrHook substrate is the active development target — ADR-006 Phase 3 closed at 1.8.2 (substrate-independence reached), [ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) (Accepted 2026-05-23) gave it its concurrency hardening and integration tests, and [ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md) (Accepted 2026-11-20, Step 7 under way) now sequences the production-suitability work: how a session ends, a debugger worker per session, recovery from a lost debugger, and the evidence on every platform. Iteration speed matters here; the global tool would lag. To iterate on Mercury MCP code itself, manually edit `.mcp.json` to point at `dotnet run --project src/Mercury.Mcp`. The **debug-state visualization** views (ADR-012 — `drhook-viz-tui` and `drhook-viz-console`, installed as global tools, or run via `dotnet run --project src/DrHook.Viz.Tui`) are standalone, **human-launched** processes that connect to the active session's rendezvous socket and render the live debug-state; they are not part of the MCP surface, and terminating a view never affects the LLM-owned debug session.

See **[DRHOOK.md](DRHOOK.md)** for the DrHook debugging workflow (observe-before-fixing), the 26-tool MCP reference, how to run each test kind, and the probe corpus — the runtime-observation counterpart to [MERCURY.md](MERCURY.md). **Before driving DrHook, read its "Lifecycle discipline & common pitfalls" section** — DrHook is the first debugger built for an LLM operator, so there is no training corpus on using one and that section is the training surface: no `Debugger.Break()` crutch (the launch hold-gate arms breakpoints pre-main for `dotnet exec`); end sessions with `drhook_stop`, not `drhook_kill` (kill is the anomaly escape hatch); clean up orphaned targets you can see in `drhook_processes`; **one runtime version per session** — a debugger process locks to the first target's runtime version (finding 86; a mismatch fails with `0x80131C3C`, `CORDBG_E_DEBUG_COMPONENT_MISSING`, which DrHook refuses up front), and drhook-mcp runs each session in a fresh debugger worker, `drhook-worker` (ADR-016 6.7), so the next session may be on another version without a reconnect (finding 115). A host that drives `DebugSession` in its own process (a probe, the integration suite) still locks for its whole life: pin probes with `#:property TargetFramework=net10.0`.

**Dev-time** (this repo): `.mcp.json` at repo root auto-configures Claude Code. `tools/install-tools.sh` refuses while a Sky Omega tool runs, and names each: an install would replace a running tool's files under it, and its clean deletes the build output drhook-mcp runs from. Disable the Mercury and DrHook servers in `/mcp` (and stop mercuryd) before the install, and enable them after it, which starts them on the new version.

**Production** (any repo):
```bash
claude mcp add --transport stdio --scope user mercury -- mercury-mcp
claude mcp add --transport stdio --scope user drhook -- drhook-mcp
```

### Memory reflex (Lucy — read first)

Your cognition memory lives in the **Mercury MCP** (`mcp__mercury__*`) — your *direct* channel; recall and record go through it, reflexively. (The `mercury` CLI reaches the same store too, but that role is Martin inspecting your memory — you have the better channel. The CLI *is* your path to **other** stores you have no MCP channel to, e.g. the 21.3B Wikidata reference store.)

Recall is recognition, not search. **The `lucy` skill is the recall method** — invoke it when a topic, decision, component (Mercury/DrHook/Lucy/James/Minerva), bug, ADR, or finding recurs: at session start and whenever one surfaces mid-session. A SessionStart/UserPromptSubmit hook fires this as attention (proto-James; the skill is proto-Lucy). For a narrow lookup, `mercury_query` directly.

**The one rule:** always query the `GRAPH ?g { … }` union — a bare query hits the empty default graph and recalls nothing. **Declare every PREFIX** — an undeclared prefix is an error (before 1.12.0 it could return empty *silently*). Use `text:match(?v,"term")` (trigram) for substring recall.

**Record reflexively:** write observations to Mercury (`mercury_update`) as they happen.

### Semantic Memory

Mercury MCP provides persistent semantic memory across sessions. The store at `<stores>/mcp/` (see [Global Tools](#global-tools) for the per-platform path) survives between sessions — what you write, future sessions can query.

**At session start:** check what's in memory. If `mercury_stats` reports that the store holds nothing (`Held: 0`), follow the bootstrap procedure in [MERCURY.md](MERCURY.md) to load foundational knowledge from `docs/knowledge/bootstrap.ttl`.

**During the session:** record observations, discoveries, and decisions in Mercury *as they happen* — don't wait to be asked. Create a session graph, add findings as they emerge. This is reflexive, not prompted. If you discover something, store it immediately.

**At session end:** consider what's worth consolidating.

See **[MERCURY.md](MERCURY.md)** for when, why, and how to use semantic memory — including EEE discipline, provenance conventions, and consolidation patterns.

## In-Flight Work: ADRs

Architecture Decision Records track planning and progress for complex features:

```bash
ls docs/adrs/             # Cross-cutting ADRs (e.g., ADR-000 repo structure)
ls docs/adrs/mercury/     # Mercury ADRs
ls docs/adrs/minerva/     # Minerva ADRs
ls docs/adrs/drhook/      # DrHook ADRs
```

### ADR Status Lifecycle (EEE-aligned)

ADR statuses map directly to the EEE methodology. This is mandatory — every ADR must use exactly one of these statuses:

| Status | EEE Phase | Meaning |
|--------|-----------|---------|
| **Proposed** | Emergence | Unknown unknowns surfaced, decision drafted. Not yet validated. |
| **Accepted** | Epistemics | Decision validated, approach approved, ready for engineering. |
| **Completed** | Engineering | Fully implemented, tests passing, integrated into codebase. |
| **Superseded** | — | Replaced by a newer ADR (link to successor required). |
| **Deferred** | — | Validated but implementation postponed (reason required). |

**Status format:** `**Status:** Value — date` (e.g., `**Status:** Completed — 2026-03-10`)

**Transitions:** Proposed → Accepted → Completed (normal path). Any status → Superseded or Deferred.

**ADR workflow:** Draft ADR (Proposed) → validate approach (Accepted) → implement and verify (Completed). Update the ADR status **and** the corresponding index README when transitioning.

See individual ADRs for current implementation status. Don't duplicate progress tracking in CLAUDE.md.

## Codebase Statistics

See **[STATISTICS.md](STATISTICS.md)** for line counts, benchmark summaries, and growth tracking. Update after significant changes.

## Project Overview

Sky Omega is a semantic-aware cognitive assistant with zero-GC performance design. The codebase targets .NET 10 with C# 14, and builds with the newest released SDK installed, 10 or 11: a repo-root `global.json` says `latestMajor`, so elite, whose CPU cannot run .NET 11, builds the same source with SDK 10 ([ADR-011](docs/adrs/ADR-011-dotnet-11-sdk-builds-for-dotnet-10.md)). What is built runs on the newest released .NET installed: on .NET 11 where it is, on .NET 10 on elite (`RollForward` in `Directory.Build.props`). Keep the .NET 10 runtime beside SDK 11: DrHook's debug targets run on it. Do not raise `LangVersion` or add a `net11.0` target: SDK 10 builds neither. `Directory.Build.props` builds file-based apps for net10.0 too (under SDK 11 they would be net11, mixing runtime versions and breaking DrHook debugging — finding 86). The variable `DOTNET_ROLL_FORWARD` overrides `RollForward` for one run: `Minor` runs a build on .NET 10, and `LatestMajor` moves DrHook's debug targets to .NET 11 too. The same `global.json` selects **Microsoft.Testing.Platform** as the `dotnet test` runner: every test project is an MTP executable (`xunit.v3`, or `MSTest.Sdk` for the DrHook integration suite), so `dotnet test` at the root runs the whole solution. The one legacy VSTest project (a DrHook debug target) is isolated outside the solution — see [DRHOOK.md](DRHOOK.md#running-the-tests). The core library (Mercury) has **no external dependencies** (BCL only). Mercury exposes **30 public types** (2 facades, 2 protocol, 13 storage, 9 diagnostics, 2 compression, 2 delegates); all other types are internal.

### Solution Structure

**IDE Views:** Visual Studio, Rider, and VS Code support both *Solution View* (virtual folders defined in `.sln`) and *Filesystem View* (actual directory structure). This solution uses virtual folders to provide logical grouping for developers:

- **Solution View**: ADRs appear under their substrate (Mercury/Minerva), architecture docs under Documentation
- **Filesystem View**: All docs live in `docs/` with consistent paths for linking

Both views are valid and useful. Solution View is optimized for browsing by role (architect, developer), while Filesystem View reflects the actual repository structure.

```
SkyOmega.sln
├── docs/
│   ├── adrs/                # Architecture Decision Records
│   │   ├── mercury/         # Mercury-specific ADRs
│   │   ├── minerva/         # Minerva-specific ADRs
│   │   └── drhook/          # DrHook-specific ADRs
│   ├── api/                 # API documentation
│   ├── architecture/        # Conceptual documentation
│   ├── articles/            # Publication arc (LinkedIn, talk-pages, narratives)
│   ├── knowledge/           # Shared semantic knowledge (Turtle files, see MERCURY.md)
│   ├── limits/              # Limits register — characterized-but-deferred items
│   ├── memos/               # Long-form analysis (comparison-plane memo, etc.)
│   ├── releases/            # Release notes
│   ├── roadmap/             # The roadmap (roadmap.md), and earlier plans kept as history
│   ├── specs/               # External format specifications
│   │   ├── rdf/             # RDF specs (future: SPARQL, Turtle, etc.)
│   │   └── llm/             # LLM specs (GGUF, SafeTensors, Tokenizers)
│   ├── tutorials/           # Getting started + per-tool tutorials
│   └── validations/         # Measurement records (substrate-grade evidence)
├── src/
│   ├── Mercury/             # Knowledge substrate - RDF storage and SPARQL (BCL only)
│   │   ├── Http/            # Mercury's own HTTP/1.1 server on sockets (ADR-070), under SparqlHttpServer and SolidServer
│   │   ├── NTriples/        # Streaming N-Triples parser
│   │   ├── Rdf/             # Triple data structures
│   │   ├── RdfXml/          # Streaming RDF/XML parser
│   │   ├── Sparql/          # SPARQL parser and query execution
│   │   │   ├── Execution/   # Query executor, results, query planning
│   │   │   │   ├── Expressions/ # Filter/BIND evaluation, filter analysis
│   │   │   │   ├── Federated/   # SERVICE clause, LOAD, remote execution
│   │   │   │   └── Operators/   # One file per scan operator (ref structs)
│   │   │   ├── Parsing/     # SparqlParser, RdfParser (zero-GC parsing)
│   │   │   ├── Patterns/    # PatternSlot, QueryBuffer (Buffer+View pattern)
│   │   │   └── Types/       # One file per SPARQL type (Query, GraphPattern, etc.)
│   │   ├── Storage/         # B+Tree indexes, atom storage, WAL
│   │   └── Turtle/          # Streaming RDF Turtle parser
│   ├── Mercury.Abstractions/ # Shared interfaces and types (RdfFormat, Results)
│   ├── Mercury.Runtime/     # Runtime utilities (BTreeFile, CrossProcessStoreGate, DiskSpaceGuard, ProcessMemoryProbe, SparseFile, TempPath, ToolVersion; IO: MercuryPorts, PipeServer, PipeClient, ReplSession)
│   ├── Mercury.Serving/     # What a process that holds one store does (ADR-065 D11), BCL only: StoreSession, StoreArguments, ReplSessions, AttachClient, EndpointCertificate. Used by mercury, mercury-mcp, mercuryd, mercury-sparql, mercury-turtle
│   ├── Mercury.Hosting/     # A store served until it is stopped, on the Generic Host (ADR-065 D11): StoreHost, the HTTP and attach-pipe hosted services, StopSignals, IisModule (what IIS's module for ASP.NET Core gives mercuryd). Used by mercury-mcp, mercuryd
│   ├── Mercury.Daemon/      # mercuryd: one store served until it is stopped, as a service (ADR-065); a minimal host over Mercury.Hosting
│   ├── Mercury.Cli/         # Mercury CLI tool (persistent store)
│   ├── Mercury.Cli.Sparql/  # SPARQL engine CLI (thin shim over Mercury.Sparql.Tool)
│   ├── Mercury.Cli.Turtle/  # Turtle parser CLI (thin shim over Mercury.Turtle.Tool)
│   ├── Mercury.Sparql.Tool/ # SPARQL CLI logic as testable library
│   ├── Mercury.Turtle.Tool/ # Turtle CLI logic as testable library
│   ├── Mercury.Mcp/         # MCP server for Claude
│   ├── Mercury.Pruning/     # Dual-instance pruning with copy-and-switch
│   ├── Mercury.Solid/       # Solid protocol server (authentication, access control, N3)
│   │
│   ├── Minerva.Core/        # Thought substrate - tensor inference (BCL only)
│   │   ├── Weights/         # GGUF and SafeTensors readers
│   │   ├── Tokenizers/      # BPE, SentencePiece tokenizers
│   │   ├── Tensors/         # Tensor operations
│   │   └── Inference/       # Model inference
│   ├── Minerva.Cli/         # (placeholder dir, no csproj yet)
│   ├── Minerva.Mcp/         # (placeholder dir, no csproj yet)
│   │
│   ├── DrHook.Engine/       # Runtime observation substrate — BCL + P/Invoke + source-gen COM; ICorDebug via per-RID libdbgshim; EventPipe for processes/snapshot. Replaced netcoredbg-DAP src/DrHook/ at 1.8.2.
│   │   ├── Interop/         # CorDebug COM surface, MetadataResolver, Eval, Variables, Frames, Breakpoints, Stepping, DbgShim, ManagedCallbackHost
│   │   ├── Diagnostics/     # ProcessAttacher, StackInspector (EventPipe)
│   │   ├── Observation/     # ProcessInspector
│   │   └── Transport/       # DebugStateServer (UDS publisher) + DebugStateWireMapper (domain→wire) — debug-state visualization (ADR-012 Phase 2)
│   ├── DrHook.Wire/         # Zero-dependency NDJSON protocol contract — Wire* DTOs + source-gen WireCodec + WireRendezvous (ADR-012 Phase 2). BOTH the server and every view depend on it.
│   ├── DrHook.Viz/          # Shared BCL-only client library — DebugStateClient + DebugStateClientModel + IDebugStateView; references ONLY DrHook.Wire (the GUI never drags in the engine's native deps)
│   ├── DrHook.Viz.Tui/      # Full-screen TUI dashboard — `drhook-viz-tui`, redraw-in-place panes (stack, source, locals, breakpoints, braid, console, anomalies). BCL Console + ANSI only (ADR-012 Q2).
│   ├── DrHook.Viz.Console/  # First console view — `drhook-viz-console`, a thin IDebugStateView that tails the live debug-state. The first proper DrHook debuggee. (TUI/Avalonia views are later phases over the same client.)
│   ├── DrHook.Mcp/          # MCP server for .NET runtime inspection — 26 tools (lifecycle + stepping + breakpoints + inspection/expand + drains + processes + snapshot + snapshot-image + capture-visual), all backed by DrHook.Engine; the supervisor of the debugger workers (ADR-016 6.7)
│   ├── DrHook.Worker/       # drhook-worker — the debugger in a process of its own, one per session: EngineSteppingSession, relayed to by drhook-mcp over stdin/stdout; the only DrHook process that loads dbgshim/mscordbi
│   │
│   └── SkyOmega.Bcl/        # BCL extensions (ChunkedList/ChunkedArray, BitVector, SplitMix64Hash)
├── tests/
│   ├── Mercury.Tests/       # Mercury xUnit tests
│   │   ├── Diagnostics/     # Diagnostic system tests
│   │   ├── Fixtures/        # Test fixtures and helpers
│   │   ├── Http/            # HTTP server tests (bytes sent to its socket)
│   │   ├── Infrastructure/  # Cross-cutting tests (allocation, concurrency, buffers)
│   │   ├── Owl/             # OWL/RDFS reasoning tests
│   │   ├── Rdf/             # RDF format parser/writer tests
│   │   ├── Repl/            # REPL session tests
│   │   ├── Serving/         # Mercury.Serving tests (opening a store, the shared options, the REPL session)
│   │   ├── Sparql/          # SPARQL parser, executor, protocol tests
│   │   ├── Storage/         # Storage layer tests (QuadStore, AtomStore, WAL)
│   │   └── W3C/             # W3C conformance test suites
│   ├── Mercury.Hosting.Tests/ # Mercury.Hosting tests (a store served on the Generic Host, closed when the host stops; mercuryd and mercury-mcp run as processes, and mercury attached to them)
│   ├── Mercury.Solid.Tests/ # Mercury Solid protocol tests
│   ├── SkyOmega.Bcl.Tests/  # SkyOmega.Bcl xUnit tests
│   ├── Minerva.Tests/       # (placeholder dir, no csproj yet)
│   ├── w3c-json-ld-api/     # W3C JSON-LD conformance test suite data
│   └── w3c-rdf-tests/       # W3C RDF conformance test suite data
├── benchmarks/
│   ├── Mercury.Benchmarks/  # Mercury BenchmarkDotNet tests
│   └── Minerva.Benchmarks/  # (placeholder dir, no csproj yet)
└── examples/
    ├── Mercury.Examples/    # Mercury usage examples
    └── Minerva.Examples/    # (placeholder dir, no csproj yet)
```

## API Usage Examples

For detailed code examples of all APIs, see **[docs/api/api-usage.md](docs/api/api-usage.md)**.

## Architecture

### Component Layers

```
Sky (Agent) → James (Orchestration) → Lucy (Semantic Memory) → Mercury (Storage)
                                   ↘ Mira (Surfaces) ↙
```

- **Sky** - Cognitive agent with reasoning and reflection
- **James** - Orchestration layer with pedagogical guidance
- **Lucy** - RDF triple store with SPARQL queries
- **Mira** - Presentation surfaces (CLI, chat, IDE extensions)
- **Mercury** - B+Tree indexes, append-only stores, memory-mapped files
- **Minerva** - Tensor inference (BCL only), HW interop in C/C++

For the vision, methodology (EEE), and broader context, see [docs/architecture/narratives/sky-omega-convergence.md](docs/architecture/narratives/sky-omega-convergence.md).

### Technical Reference

Detailed subsystem documentation — read on demand when working on specific areas:

- **[Mercury Internals](docs/architecture/technical/mercury-internals.md)** — storage layer, durability/WAL design, concurrency, zero-GC patterns, pruning, parsers, writers
- **[Compression](docs/architecture/technical/compression.md)** — bzip2 decompression: the two streams and their errors, the format, CRC, parallel decoding and its limits, tests and fixtures
- **[SPARQL Reference](docs/architecture/technical/sparql-reference.md)** — supported features, operator pipeline, EXPLAIN symbols, result formats, content negotiation, temporal extensions, OWL reasoning, HTTP server
- **[Production Hardening](docs/architecture/technical/production-hardening.md)** — infrastructure abstractions, query optimization, full-text search, benchmarking workflow, NCrunch configuration, cross-process coordination

## Code Conventions

- All parsing methods follow W3C EBNF grammar productions (comments reference production numbers)
- Use `[MethodImpl(MethodImplOptions.AggressiveInlining)]` for hot paths
- Prefer `ReadOnlySpan<char>` over `string` for parsing operations
- Use `unsafe fixed` buffers for small inline storage when needed
- Memory time is implicit on a Cognitive store - every period of a quad has the time it was memorized and the time it was forgotten, set by the store's clock (ADR-061); no writer states a time

### Culture Invariance

All numeric and date formatting in RDF/SPARQL code paths MUST use `CultureInfo.InvariantCulture` to ensure consistent output across all locales:

```csharp
// Integers
value.ToString(CultureInfo.InvariantCulture)

// Doubles/Floats
value.ToString("G", CultureInfo.InvariantCulture)

// DateTimes
dt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
```

**Rationale:** Swedish locale uses `,` as decimal separator, but W3C RDF/SPARQL specifications require `.` for numeric literals. See [ADR-014](docs/adrs/mercury/ADR-014-culture-invariance.md) for details.

## Git Conventions

Work goes to `develop`, the default branch, straight to the branch. `main` holds releases only: at a release it is moved
forward to develop's release commit, on Martin's word, and tagged there
([ADR-012](docs/adrs/ADR-012-releases-on-github.md)). CI runs on both.

Include a `Host:` trailer in commit messages to track which machine the commit came from:

```
fix(tools): separate build from pack to avoid stale obj race

The install-tools scripts now run `dotnet build -c Release` before
`dotnet pack --no-build`, preventing race conditions.

🤖 Generated with [Claude Code](https://claude.com/claude-code)

Co-Authored-By: Claude Opus 4.5 <noreply@anthropic.com>
Host: elite
```

## Design Philosophy

Sky Omega values:
- **Simplicity over flexibility** - fewer moving parts, less to break
- **Append-only where possible** - naturally crash-safe, simpler recovery
- **Zero external dependencies for core library** - Mercury is BCL only; dev tooling (tests, benchmarks) can use standard packages
- **Zero-GC on hot paths** - predictable latency for cognitive operations
