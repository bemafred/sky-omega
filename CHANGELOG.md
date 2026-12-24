# Changelog

All notable changes to Sky Omega will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

**Current release: [Sky Omega 1.12.0](#1120---2026-12-24)** — released 2026-12-24; **A program that hangs is diagnosed, and a query's mistake is told.** `drhook_threads` shows every thread of a halted program, the lock it waits for and who holds it, and `drhook_attach` halts a program without a breakpoint (ADR-018). In Mercury an undeclared prefix or an unknown function is an error wherever it stands; it gave an empty answer. A declared prefix works in aggregates and `HAVING`, and a cast is known by its IRI. Every debugger tool was tried in every state a session can be in. The tools run on .NET 11 where it is installed (ADR-011). See [docs/releases/1.12.0.md](docs/releases/1.12.0.md). Previous: [Sky Omega 1.11.0](#1110---2026-12-22) — released 2026-12-22; **DrHook: what the target's collections did, and a getter that never returns.** Every reply says what the target's garbage collections did since the one before, and how much of their time was the debugger's doing (ADR-019). A condition's getter that does not return is reported with where it is stuck, and the session stays usable (ADR-020). `drhook_attach` holds its target until the breakpoint is set. A session that ended during an unfinished step crashed the debugger worker or left an attached target halted, and no longer does. Mercury's code is 1.10.3's. See [docs/releases/1.11.0.md](docs/releases/1.11.0.md). Previous: [Sky Omega 1.10.3](#1103---2026-12-21) — released 2026-12-21; **Mercury: a store by its name, and mercury-mcp where Unix sockets are refused.** `mercury -a <name>` attaches to the server of the store of that name. `mercury --store <name>` asks before it makes a store, and in a script needs `--create` to make one. `mercury --list` names the stores, and says which are in use. `mercury-mcp --no-pipe` serves in a sandbox that refuses Unix sockets. DrHook's code is 1.10.2's. See [docs/releases/1.10.3.md](docs/releases/1.10.3.md). Previous: [Sky Omega 1.10.2](#1102---2026-12-21) — released 2026-12-21; **DrHook: a step runs to the next line. Mercury: mercuryd says which .NET it runs on.** `drhook_step_over` and `drhook_step_into` moved one IL instruction, and now end on the next line of the user's code. An audit of DrHook's promises against its code brought more fixes, among them that a removed breakpoint stops the session no more, and that an unhandled exception stops it though an exception breakpoint is armed. mercuryd's systemd unit is `Type=notify`, and `systemctl status` shows its version and the .NET it runs on; the new unit is copied after the tools are installed. The attach server flushes once per answer. See [docs/releases/1.10.2.md](docs/releases/1.10.2.md). Previous: [Sky Omega 1.10.1](#1101---2026-12-15) — released 2026-12-15; **Mercury: an attached mercury writes every answer.** `mercury --attach` took a table row ending in "> " for the server's prompt, as a row does whose last cell holds an IRI or a typed literal. It wrote the rest of the table with the next answer, and at the end of its input it detached with the last answer unread, and ended 0. It writes what the server answers as it comes now, and looks for no prompt. A pipe server's stop leaves no instance of its name. See [docs/releases/1.10.1.md](docs/releases/1.10.1.md). Previous: [Sky Omega 1.10.0](#1100---2026-12-14) — released 2026-12-14; **Mercury: a server for each individual's store, reached by its store. DrHook: only an unhandled exception stops a session by default.** `mercury-mcp --store <name>` serves another individual's Cognitive store beside the default one, on a port of its own ([ADR-068](docs/adrs/mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md)). A store's attach socket is `<store>/mercury.sock`, whichever tool serves it, and `mercury --attach --store <name>` reaches it; on Windows the pipe is `mercury-<full path of the store>`, and a taken name fails the start. Tools of 1.9 and 1.10 do not find each other's servers: install them together. An attached mercury answers an update or an ASK, and ends. DrHook: with no exception breakpoint armed, only an unhandled exception stops a session, and `drhook_kill` no longer reports a lost stop. See [docs/releases/1.10.0.md](docs/releases/1.10.0.md). Previous: [Sky Omega 1.9.1](#191---2026-11-30) — released 2026-11-30; **Mercury: a store's host watches no directory. Tools: an install refuses while a Sky Omega tool runs.** mercuryd as a systemd unit on elite held 65,118 of its user's 65,536 inotify watches and listened 80 s after its store was open: the Generic Host's defaults watched its working directory, `/`, and every directory below it, for a settings file mercuryd does not read. The host of a served store reads no configuration now. `install-tools` names each Sky Omega tool that runs, says how to stop it, and installs nothing while one runs. DrHook: the exit-delivery bound does not count a stall of the waiting thread. See [docs/releases/1.9.1.md](docs/releases/1.9.1.md). Previous: [Sky Omega 1.9.0](#190---2026-11-28) — released 2026-11-28; **Mercury: mercuryd, one store served by one process until it is stopped, as a service. DrHook: every session runs in a debugger worker of its own, and drhook-mcp discards one that hangs or loses its debugger.** `mercuryd` serves one named store over HTTP and its REPL on an attach socket, with Windows service support (not yet run as a service, ADR-065 Step 9) and a systemd unit for Linux, and is installed with the tools; `mercury --attach` with a store attaches to its mercuryd, the endpoint listens on several addresses, and `SERVICE` works from every tool ([ADR-065](docs/adrs/mercury/ADR-065-mercuryd.md)). A write waits outside the store's lock, a close waits for the reads in progress, and a prune of a served store is refused ([ADR-066](docs/adrs/mercury/ADR-066-a-write-waits-for-the-reads-in-progress.md)). `BNODE(label)` is one node per solution; JSON-LD keeps a base direction; a store pool has no disk budget unless one is given. drhook-mcp loads no debugger: each session runs in `drhook-worker`, whose health drhook-mcp checks every 5 s, and a worker that hangs or loses its debugger is discarded, its owned target ended and the act journaled. A target that dies during a debugger request no longer leaves DrHook unusable (finding 105), and the next session may run on another runtime version without a reconnect (finding 115). On Windows `drhook_stop` asks a launched target to exit with CTRL+BREAK, and a CTRL+C or CTRL+BREAK reaches a debugged target; a detach leaves no callback un-continued ([ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md)). See [docs/releases/1.9.0.md](docs/releases/1.9.0.md). Previous: [Sky Omega 1.8.44](#1844---2026-11-20) — released 2026-11-20; **Mercury: the store keeps when it memorized and when it forgot, and Cognitive SPARQL asks about both. DrHook: a stop detaches first; a Windows launch attaches in time.** A Cognitive store keeps two times per period of a quad, on its own clock, and no writer states them; a delete forgets and keeps the period it ends. `MEMORIZED` and `FORGOTTEN` after a triple pattern bind and select those times with `SINCE` and `BEFORE`, and `INCLUDING FORGOTTEN` after a query lets every pattern see forgotten memories; `AS OF`, `DURING` and `ALL VERSIONS` are gone ([ADR-061](docs/adrs/mercury/ADR-061-a-facts-own-times.md)). `QueryCurrent` yields `ResolvedQuad` on every profile and `QueryMemories` the two times on Cognitive ([ADR-062](docs/adrs/mercury/ADR-062-what-a-read-yields.md)); a prune keeps what is remembered with its times; an index file that outgrew its first size no longer crashes the process ([ADR-063](docs/adrs/mercury/ADR-063-an-index-file-grows-by-extents.md)); Graph and Minimal number each fact's states, and a store in their earlier layout is refused ([ADR-064](docs/adrs/mercury/ADR-064-a-facts-states.md)). `drhook_stop` detaches before it ends a launched target, which removes DrHook's own trigger of the macOS CI hang (finding 110), and a Windows launch attaches while the runtime is held (finding 111). See [docs/releases/1.8.44.md](docs/releases/1.8.44.md). Previous: [Sky Omega 1.8.43](#1843---2026-11-14) — released 2026-11-14; **DrHook: a view shows the target's state as it is now, to the end. Mercury: a store has one clock; a write is decided once.** A view was told the target's state at stops only, so the dashboard kept showing the last stop while the target ran and after it exited; a snapshot is now published when a resumed target has run for 250 ms and when it exits, with how it ended, and the server sends what was published before it stops. The dashboard's braid pane puts the lifecycle events between two hypotheses on one line, and its console pane shows lines ([ADR-012](docs/adrs/drhook/ADR-012-debug-state-surfaces.md)). [ADR-061](docs/adrs/mercury/ADR-061-a-facts-own-times.md) is Accepted and its first two steps are built: every memorized and forgotten time is a reading of the store's one clock, and a write on a Cognitive store is decided once from what the store holds, so `INSERT DATA` of remembered facts reports 0; the log has four new records. See [docs/releases/1.8.43.md](docs/releases/1.8.43.md). Previous: [Sky Omega 1.8.42](#1842---2026-11-14) — released 2026-11-14; **DrHook: the views are tools that wait for a session and show it from its start. Mercury: `NOW()` is one value per query; date arithmetic.** `drhook-viz-tui` and `drhook-viz-console` are global tools; the dashboard can be started before any session, waits, and connects to each session in turn, and a view that connects late is sent what the session emitted until then, so it shows the launch's hypothesis and the target's output from its first line ([ADR-012](docs/adrs/drhook/ADR-012-debug-state-surfaces.md)). `NOW()` was read at every call, so `BIND` over 1,000 rows gave 773 values; it is read once per query execution. A dateTime or date plus or minus a duration, and their differences, are evaluated, so a query can select what was recorded in the last week. For C# callers `ValidFrom`/`ValidTo` are `MemorizedAt`/`ForgottenAt`; no stored byte moved. The AvaTerm terminal emulator is in the repository as `poc/avalonia-term`, the evidence for [Mira ADR-004](docs/adrs/Mira/ADR-004-omega-terminal-first.md). See [docs/releases/1.8.42.md](docs/releases/1.8.42.md). Previous: [Sky Omega 1.8.41](#1841---2026-11-11) — released 2026-11-11; **Mercury: the W3C suite cannot lose a test silently; a literal is well-formed by one rule in every format. DrHook: a session's end and a failed launch say what happened.** A Git update moved the rdf-tests submodule to data whose RDF 1.2 manifests no longer include the RDF 1.1 ones, and the suite ran 1,844 tests instead of 2,827, all passing; each format now loads both, a guard fails on a manifest no suite loads or lists, and the pin moves only in a commit that runs the suite ([ADR-059](docs/adrs/mercury/ADR-059-every-w3c-test-runs.md)). The parsers check a language tag (BCP 47), a base direction and a datatype by one rule; TriG took a blank node as a datatype. DrHook reports how a target ended and why a launch failed, handles `DebuggerError` as documented, and its snapshot captures stacks and thread states. See [docs/releases/1.8.41.md](docs/releases/1.8.41.md). Previous: [Sky Omega 1.8.40](#1840---2026-11-06) — released 2026-11-06; **Mercury: a killed store keeps its committed writes; the MCP tool's output parses back. DrHook: why a crashing target can disable the debugger.** A store killed after a commit lost the write and reused atom IDs on restart, so older quads resolved to newer terms; a commit now makes its atoms durable before the WAL commit ([ADR-058](docs/adrs/mercury/ADR-058-wal-replay-restores-consistent-store.md)), and mercury-mcp closes its store before a stop signal ends it. `mercury_query` writes CONSTRUCT and DESCRIBE as N-Triples and SELECT as SPARQL 1.1 TSV, so a quote or line break in a literal no longer breaks the output. DrHook: a target that dies while mscordbi waits on it leaves the debugger blocked in its process, because mscordbi's PAL never re-checks a waited process ([finding 105](poc/drhook-engine/findings/105-dll-pal-never-rechecks-a-waited-process.md)); ending the session at a crash's stop avoids it, and the debugger worker process is decided ([ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md)). See [docs/releases/1.8.40.md](docs/releases/1.8.40.md). Previous: [Sky Omega 1.8.39](#1839---2026-10-30) — released 2026-10-30; **Mercury: parsers read short reads and a byte order mark; one literal split; one writer per results format.** TriG, RDF/XML and N3 Patch read through one reading layer that refills itself and decodes UTF-8: RDF/XML looped forever on a stream returning one byte per read and misread non-ASCII element names, and N3 Patch read café as cafÃ©. Every parser skips a byte order mark at the start of a document. An N3 Patch body starting with % looped forever, and a patch using `a` did nothing. RDF/XML has one root element and no text outside it. One split of a stored literal fixes RDF/XML output and the full-text index at an internal quote. The endpoint and the SPARQL tool write results through one writer per format, so CSV, TSV and JSON follow the specs, and CONSTRUCT and Solid GET write every format they name. See [docs/releases/1.8.39.md](docs/releases/1.8.39.md). Previous: [Sky Omega 1.8.38](#1838---2026-10-30) — released 2026-10-30; **Mercury: written text has no byte order mark; the pruning audit log is N-Quads.** Eleven writers began with a UTF-8 byte order mark: SPARQL HTTP responses (JSON included), Solid GET bodies, the JSONL metrics, the attach pipe, `mercury-turtle --output` (whose own parser rejected the file) and the pruning audit log. The audit log is written by the one N-Quads writer; it doubled angle brackets and left literals unescaped. `mercury-turtle --output-format` names all six formats. See [docs/releases/1.8.38.md](docs/releases/1.8.38.md). Previous: [Sky Omega 1.8.37](#1837---2026-10-30) — released 2026-10-30; **Mercury: one N-Triples and N-Quads parser and writer; N-Triples reads UTF-8; convert writes every format.** The N-Triples parser read UTF-8 as Latin-1, so non-ASCII text loaded from N-Triples was stored wrong (café as cafÃ©); N-Triples now reads through the N-Quads parser, which refills mid-statement and validates UTF-8. One writer writes canonical N-Triples and N-Quads, so N-Quads escapes " and \ in literals. `mercury --convert` wrote only N-Triples and now writes every format, keeping graphs; RDF/XML output declares its prefixes. CI on six platforms; the RDF 1.2 tests run (154 known failures, all RDF 1.2 features). See [docs/releases/1.8.37.md](docs/releases/1.8.37.md). Previous: [Sky Omega 1.8.36](#1836---2026-10-29) — released 2026-10-29; **Mercury: RDF/XML namespaces by Namespaces in XML.** A namespace declaration ends with its element; an undeclared prefix is an error (it was read as an empty namespace, so eg:p became <p>), and rdf must be declared; RDF/XML's attributes are matched by namespace, so the RDF namespace may have any prefix; a property element's rdf:value makes its object a blank node. See [docs/releases/1.8.36.md](docs/releases/1.8.36.md). Previous: [Sky Omega 1.8.35](#1835---2026-10-29) — released 2026-10-29; **Mercury: an XMLLiteral is its canonical form.** An RDF/XML parseType="Literal" is its exclusive canonical form (xml-exc-c14n): each element declares only the namespaces it uses, the default included; attributes are sorted, empty elements are start and end tags, and text and attributes are canonically escaped. An empty Literal is ""^^rdf:XMLLiteral, an empty Collection is rdf:nil, and other parseTypes are Literal. Every W3C RDF format suite passes; 6 known failures remain, all SPARQL 1.0 (8). See [docs/releases/1.8.35.md](docs/releases/1.8.35.md). Previous: [Sky Omega 1.8.34](#1834---2026-10-29) — released 2026-10-29; **Mercury: function arguments by the spec.** SPARQL's string functions take a string literal (an IRI is a type error; STR gives its text; text:match still reads IRIs); REGEX follows XPath's flags, q included, and an unknown flag is an error; the date functions take an xsd:dateTime, read by the one dateTime reader, and 24:00:00 is the next day. 8 W3C known failures remain (11). See [docs/releases/1.8.34.md](docs/releases/1.8.34.md). Previous: [Sky Omega 1.8.33](#1833---2026-10-29) — released 2026-10-29; **Mercury: IRIs and constants as their terms.** An escape of a character IRIREF excludes is a syntax error in every RDF reader; a query's relative IRIs are resolved against its BASE; a constant in a pattern, VALUES, a CONSTRUCT template or Update data is stored and matched as its RDF term, and `:p +5` is a number, not a path. 11 W3C known failures remain (31). See [docs/releases/1.8.33.md](docs/releases/1.8.33.md). Previous: [Sky Omega 1.8.32](#1832---2026-10-29) — released 2026-10-29; **Mercury: grouping and aggregates by §18.2.4 and §18.5.** A grouped query's trailing VALUES is joined with its groups; ORDER BY sorts after the SELECT expressions; HAVING and ORDER BY compute their own aggregates; COUNT counts bound, non-error values; an aggregate takes any expression; SUM and AVG have the type of their arithmetic. 31 W3C known failures remain (36). See [docs/releases/1.8.32.md](docs/releases/1.8.32.md). Previous: [Sky Omega 1.8.31](#1831---2026-10-29) — released 2026-10-29; **Mercury: syntax by the grammar, FROM as one merged graph, property paths by §18.6.** The SPARQL 1.0 triage is down to 22 known failures (from 56); a FROM dataset's default graph is the RDF merge of the FROM graphs, so a triple in two of them matches once and a path crosses between them; an alternative path is a UNION and `^(P)` is `P` reversed, translated at parse, and `p?` pairs every node with itself when both ends are unbound; ORDER BY orders IRIs by their text. See [docs/releases/1.8.31.md](docs/releases/1.8.31.md). Previous: [Sky Omega 1.8.30](#1830---2026-10-28) — released 2026-10-28; **Mercury: MIN and MAX order as ORDER BY does.** MIN and MAX read numbers only, so over dates (or any non-number) they returned nothing; they now order values as ORDER BY does and return the winning term. Found by the ADR-056 dogfood through the MCP; ADR-056 is Completed. See [docs/releases/1.8.30.md](docs/releases/1.8.30.md). Previous: [Sky Omega 1.8.29](#1829---2026-10-28) — released 2026-10-28; **Mercury: the SPARQL 1.0 suite runs, and an expression value is the RDF term** ([ADR-056](docs/adrs/mercury/ADR-056-expression-value-is-the-term.md)). SPARQL 1.0: 427 of 483 (was 359 when wired in). The evaluator keeps the term it read and compares by the operator mapping with SPARQL's errors; BIND and SELECT expressions return terms (`"2"^^xsd:integer`, `"a"`); strings are not coerced to numbers; each loaded document's blank nodes are its own; expansions have no size limits. See [docs/releases/1.8.29.md](docs/releases/1.8.29.md). Previous: [Sky Omega 1.8.28](#1828---2026-10-28) — released 2026-10-28; **Mercury: DESCRIBE reads every graph.** DESCRIBE read only the default graph, so it described nothing in a store that keeps its triples in named graphs; it now reads the default and every named graph (or the FROM / FROM NAMED graphs), through AS OF, DURING and ALL VERSIONS. See [docs/releases/1.8.28.md](docs/releases/1.8.28.md). Previous: [Sky Omega 1.8.27](#1827---2026-10-28) — released 2026-10-28; **Mercury: DESCRIBE, SELECT *, $x and blank nodes follow the spec** ([ADR-055](docs/adrs/mercury/ADR-055-query-where-one-parse.md) D1, D3, D7). DESCRIBE describes its targets; `$x` and `?x` are one variable; `SELECT *` lists the in-scope variables, including those no row binds; a blank node in a pattern acts as a variable; CONSTRUCT applies ORDER BY, LIMIT and OFFSET. See [docs/releases/1.8.27.md](docs/releases/1.8.27.md). Previous: [Sky Omega 1.8.26](#1826---2026-10-28) — released 2026-10-28; **Mercury: a query's WHERE is parsed once** ([ADR-055](docs/adrs/mercury/ADR-055-query-where-one-parse.md)). The flat WHERE parse and everything that read it are deleted; VALUES no longer drops data past 16 values, a VALUES after ASK or CONSTRUCT is applied, text after a query is an error, and EXPLAIN draws the plan that runs. See [docs/releases/1.8.26.md](docs/releases/1.8.26.md). Previous: [Sky Omega 1.8.25](#1825---2026-10-27) — released 2026-10-27; **Mercury: no silent drops, LIMIT 0, one route for every WHERE.** Update templates silently kept at most 8 triples per GRAPH block (a memory write stored 8 of 25); LIMIT 0 returned every row; DISTINCT with GROUP BY changed counts; a WHERE without triple patterns had its own evaluator. See [docs/releases/1.8.25.md](docs/releases/1.8.25.md). Previous: [Sky Omega 1.8.24](#1824---2026-10-27) — released 2026-10-27; **Mercury: every result row keeps its own column names.** Column names came from the first SELECT row and later rows were read by position, so OPTIONAL values vanished and UNION rows got the wrong names; each row is now named by its own bindings. See [docs/releases/1.8.24.md](docs/releases/1.8.24.md). Previous: [Sky Omega 1.8.23](#1823---2026-10-27) — released 2026-10-27; **Mercury: DELETE ends a fact's valid time** ([ADR-054](docs/adrs/mercury/ADR-054-delete-ends-valid-time.md)). A delete erased the fact from every AS OF view; it now closes its valid time, Retract is the separate "recorded in error" operation, and `mercury --repair-deletes` repairs erased history. See [docs/releases/1.8.23.md](docs/releases/1.8.23.md). Previous: [Sky Omega 1.8.22](#1822---2026-10-27) — released 2026-10-27; **Mercury: one pattern path for SPARQL UPDATE** ([ADR-052](docs/adrs/mercury/ADR-052-update-where-one-pattern-path.md), Completed). An Update's WHERE is parsed and evaluated like a query's; six count-gated routes that silently wrote nothing or deleted too much are deleted. See [docs/releases/1.8.22.md](docs/releases/1.8.22.md). Previous: [Sky Omega 1.8.21](#1821---2026-10-27) — released 2026-10-27; **DrHook: an attach waits for the target's runtime debugger.** On Linux and macOS an attach in the first milliseconds of a target's startup could kill the debugger host (a runtime defect in mscordbi); DrHook now waits for the target's `.NET Debugger` thread ([finding 99](poc/drhook-engine/findings/99-attach-before-debugger-started-segv.md)). See [docs/releases/1.8.21.md](docs/releases/1.8.21.md). Previous: [Sky Omega 1.8.20](#1820---2026-10-27) — released 2026-10-27; **DrHook: a Windows debuggee's console is isolated; a Linux host crash fixed.** A launched Windows target shared the debugger's stdin, stdout and stderr (the MCP channel); DrHook now starts it with its own pipes and NUL stdin ([finding 97](poc/drhook-engine/findings/97-windows-launch-stdio-isolation.md)). Freeing libdbgshim crashed the Linux test host when a thread that had used it exited ([finding 98](poc/drhook-engine/findings/98-dbgshim-unload-tls-destructor-segv.md)). See [docs/releases/1.8.20.md](docs/releases/1.8.20.md). Previous: [Sky Omega 1.8.19](#1819---2026-10-26) — released 2026-10-26; **DrHook on Windows arm64: the full suite passes.** The engine worked on first contact; the integration harness started every target under `/bin/bash`, and now uses direct children and a Job Object on Windows ([finding 96](poc/drhook-engine/findings/96-windows-arm64-first-run.md)). See [docs/releases/1.8.19.md](docs/releases/1.8.19.md). Previous: [Sky Omega 1.8.18](#1818---2026-10-26) — released 2026-10-26; **Mercury on Windows: presized files are sparse; first Windows arm64 run.** NTFS reserved the full presized length of Mercury's mapped files (1 TB for a bulk-mode Reference index), so 57 Mercury.Tests failed with "not enough space on the disk" on a Windows arm64 VM. Files are now marked sparse before they are sized. See [docs/releases/1.8.18.md](docs/releases/1.8.18.md). Previous: [Sky Omega 1.8.17](#1817---2026-10-26) — released 2026-10-26; **Mercury's store pool reports its state; first Linux arm64 run.** A test store pool sized from the free space on `/` instead of a small tmpfs `/tmp` made Mercury.Tests hang on a Linux arm64 VM. The pool now reports its capacity decision and every wait, and free space is measured on the path's own filesystem. See [docs/releases/1.8.17.md](docs/releases/1.8.17.md). Previous: [Sky Omega 1.8.16](#1816---2026-10-26) — released 2026-10-26; **DrHook: VSTest tests sync on the target, not the clock.** Two integration tests that failed every run on elite now wait for the target's test method instead of sleeping 500 ms ([finding 94](poc/drhook-engine/findings/94-vstest-dispose-during-handshake.md)). See [docs/releases/1.8.16.md](docs/releases/1.8.16.md). Previous: [Sky Omega 1.8.15](#1815---2026-10-26) — released 2026-10-26; **Tests run on Microsoft.Testing.Platform.** `dotnet test` at the repo root runs the whole solution again; every test project is on MTP (xunit.v3 / MSTest.Sdk), selected by `global.json`. See [docs/releases/1.8.15.md](docs/releases/1.8.15.md). Previous: [Sky Omega 1.8.14](#1814---2026-10-25) — released 2026-10-25; **DrHook: a rebuilt target stays visible.** On Linux, one .NET process whose executable was deleted or rebuilt made the engine's process listing throw, and `drhook_processes` silently hid it. Such a process now stays listed, marked `executableDeleted` ([finding 93](poc/drhook-engine/findings/93-deleted-executable-process-listing.md)). See [docs/releases/1.8.14.md](docs/releases/1.8.14.md). Previous: [Sky Omega 1.8.13](#1813---2026-10-25) — released 2026-10-25; **DrHook runs on Linux.** The dbgshim lookup, the launch spawn and the test harness were macOS-only; on Linux x64 (glibc) the integration suite now passes as it does on macOS ([finding 92](poc/drhook-engine/findings/92-linux-first-run.md)). See [docs/releases/1.8.13.md](docs/releases/1.8.13.md). Previous: [Sky Omega 1.8.12](#1812---2026-10-25) — released 2026-10-25; **Mercury: every operation of a `;`-chained SPARQL update runs** ([ADR-046](docs/adrs/mercury/ADR-046-multi-operation-update-facade.md), Completed). Through 1.8.11, `DELETE DATA {…} ; INSERT DATA {…}` ran only the DELETE, on MCP, HTTP, CLI and REPL. See [docs/releases/1.8.12.md](docs/releases/1.8.12.md). Previous: [Sky Omega 1.8.11](#1811---2026-10-24) — released 2026-10-24; **DrHook: the braid, cooperation-free visual capture, and the production pass.** The braid in the live view and saved to Mercury (`DrHook.Capture`), `drhook_snapshot_image`, `drhook_capture_visual`, findings 87–91, the UI-liveness guard, and the `drhook-viz-tui` dashboard. See [docs/releases/1.8.11.md](docs/releases/1.8.11.md). Previous: [Sky Omega 1.8.10](docs/releases/1.8.10.md) — released 2026-06-27; DrHook source-on-step views + typed value rendering. Previous: [Sky Omega 1.8.9](#189---2026-06-26) — released 2026-06-26; **DrHook debug-state visualization (ADR-012 Phases 1–2).** A surface-agnostic debug-state model the engine publishes over a Unix-domain **rendezvous socket** to human-launched views — the layered `DrHook.Wire` (protocol) / `DrHook.Viz` (client) / `DrHook.Viz.Console` (`drhook-viz-console`) stack + the transport, wired into the MCP host and **dogfooded end-to-end** (a separate view process rendered a live agent session; the view is itself the first proper DrHook debuggee). Resolves ADR-012 Q1/Q4/Q6/Q7 + the lifecycle half of Q3. See [docs/releases/1.8.9.md](docs/releases/1.8.9.md). Previous: [Sky Omega 1.8.8](docs/releases/1.8.8.md) — released 2026-06-25; **DrHook runtime-version-lock guard** — a debugger process can host the `mscordbi`/DAC of only one runtime major, so `DebugSession.GuardRuntimeLock` now refuses a mismatched-runtime launch/attach up front with an actionable error instead of an opaque `0x80131C3C` (finding 86). Previous: [Sky Omega 1.8.5](#185---2026-06-22) — released 2026-06-22; **DrHook navigable inspection + the Mercury silent-drop fix it surfaced.** A dogfooding release: DrHook's eager variable inspection (which crashed the engine on large object graphs via a native unwinder fault) was rebuilt lazy + navigable (`drhook_locals` one level + `hasChildren` + the new `drhook_expand`; [ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) inspection item + [ADR-013](docs/adrs/drhook/ADR-013-value-type-refstruct-inspection.md) D1/D2), then pointed at Mercury — where it traced a silent data-loss bug to one line: `BindingTable.Bind` dropped string literals ≥ 1023 chars from SELECT result rows on buffer overflow ([ADR-050](docs/adrs/mercury/ADR-050-growable-result-binding-buffer.md), Completed — the buffer now grows, bounded by `MaxAtomSize`). DrHook then validated the fix live. Full suite **4,699 / 0 failed / 6 skipped**; 119/119 DrHook engine tests. The hunt also surfaced DrHook's next gap ([ADR-014](docs/adrs/drhook/ADR-014-inspection-fault-containment.md), Proposed). See [docs/releases/1.8.5.md](docs/releases/1.8.5.md). Previous: [Sky Omega 1.8.4](#184---2026-06-21) — released 2026-06-21; **Mercury convergence: one execution path, one expression evaluator.** [ADR-049](docs/adrs/mercury/ADR-049-unified-expression-evaluator.md) unified FILTER and BIND onto the single SPARQL `[110] Expression` evaluator `FilterEvaluator.EvaluateToValue` (FILTER via `CoerceToBool`); `BindExpressionEvaluator` **deleted (2,336 lines)**; divergence S2 closed. Also first-released here (landed on `main` after 1.8.3): [ADR-047](docs/adrs/mercury/ADR-047-default-path-cutover.md) — the unified `TreeJoinExecutor` is the sole SPARQL execution path, the ~14 K-line slot-operator engine deleted — and the **S1 cross-format canonicalizer convergence** onto shared `RdfEscape` / `RdfIri` / `RdfNumeric`. The merge was strictly incremental, zero reverts, and corrected real conformance divergences in *both* former expression evaluators (date/time timezone-conversion, `STRDT`/`STRLANG`/`DATATYPE`, `@lang`/datatype literal parsing) — the spec, not either implementation, was the oracle. Full suite **4,699 / 0 failed / 6 skipped**; W3C conformance unchanged (421/421 SPARQL Query). See [docs/releases/1.8.4.md](docs/releases/1.8.4.md). Previous: [Sky Omega 1.8.3](#183---2026-06-06) — released 2026-06-06; **DrHook lifecycle, console isolation, and the 22-tool surface.** ADR-010 Tier 1 tool-surface rename to IDE-debugger convention + ADR-011 `stop` / `detach` / `kill` lifecycle triad with a launched debuggee's console output isolated from the MCP channel; the lifecycle is now complete for both Owned (launched) and Borrowed (attached) targets (findings F-010-1, F-010-2). One Mercury correctness fix rides along: aggregation dropped on the top-level GRAPH execution path (+4 regression tests; 421/421 conformance held). See [docs/releases/1.8.3.md](docs/releases/1.8.3.md). Previous: [Sky Omega 1.8.2](#182---2026-05-23) — released 2026-05-23; **DrHook substrate-independence reached.** `src/DrHook/` retired entirely; `DrHook.Engine` (BCL + P/Invoke + source-gen COM) is now Sky Omega's sole .NET runtime-observation substrate. The Phase 3 substrate arc named in ADR-006 closes here — every load-bearing capability validated by probes 02–40 (39 PASS + 1 documented PARTIAL on macOS/arm64). `libdbgshim` bundled per-RID via NuGet; no consumer relies on `DBGSHIM_PATH`. The successor [ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) (Proposed 2026-05-23) sequences the production-suitability work (teardown + concurrency hardening; substrate-aligned test-runner debugging; integration-test mechanism characterization; cross-platform validation campaign). See [docs/releases/1.8.2.md](docs/releases/1.8.2.md). Previous: [Sky Omega 1.8.1](#181---2026-05-22) — `DrHook.Mcp` stepping path switched from netcoredbg-DAP to `DrHook.Engine`; substrate work that enabled the switchover (BreakpointPolicy unification, exception breakpoints with subclass filtering, func-eval at exception stops, Roslyn-walker-driven conditional/interpolated expressions, `DebugSession.Pause`/`Launch`, persistent exception filter) shipped across probes 23–32. See [docs/releases/1.8.1.md](docs/releases/1.8.1.md). Previous: [Sky Omega 1.8.0](#180---2026-05-17) — released 2026-05-17; **cognitive-layers entry point.** The 1.7.x substrate-hardening line closes here. 1.8.0 is the boundary between substrate work and cognitive work — no new substrate features in this release, only the *closure* of the substrate-hardening arc and the *framing* for what cognitive-layer work begins next (Lucy → James → Mira → Sky over 1.8.x). All 18 Mercury ADRs through ADR-044 are Completed or explicitly Deferred. Substrate posture at 1.8.0 cutover: **W3C SPARQL 1.1 100/100 + Turtle/N-Triples/N-Quads/TriG/RDF-XML 100% + JSON-LD 100% of in-scope**, **4,522 / 0 failed / 6 skipped** Mercury tests, **0 substrate failures across 8,564 unique query × substrate executions** on the 1.7.x line, three paired production runs (21.3 B full + 8.17 B truthy + 150 M WGPB) on a single M5 Max laptop. See [docs/releases/1.8.0.md](docs/releases/1.8.0.md) for the substrate completion arc and [docs/roadmap/cognitive-layers.md](docs/roadmap/cognitive-layers.md) for what 1.8.x begins. Previous: [Mercury 1.7.74](#1774---2026-05-17) — released 2026-05-17; **[ADR-043](docs/adrs/mercury/ADR-043-metric-emission-decoupling.md) Metric Emission Decoupling shipped. Three-part fix bounds JSONL artefact staleness on shared-disk configurations: periodic `FileStream.Flush()` (5s default, configurable), `MetricEmissionThrottle` helper applied at merge emit site, `ProgressEmissionMinInterval` default 30s → 5s for rebuild/drain emit sites, and a new operator runbook for the separate-disk `--metrics-out` pattern. Cycle 9 trigram drain's 2-hour staleness symptom is structurally bounded. Also: `observability-discipline-systematic-not-reactive` limit Resolved at the 1.8.0 boundary (structural cure lives in James; Martin mitigates manually until cognitive layer is active).** Previous: [Mercury 1.7.73](#1773---2026-05-17) — released 2026-05-17; **[ADR-044](docs/adrs/mercury/ADR-044-sparql-update-literal-canonicalization.md) SPARQL literal canonicalization shipped: SPARQL `INSERT/DELETE DATA`, `INSERT/DELETE WHERE`, FILTER, BIND, and pattern literals now canonicalize to the same wrapped-decoded form Turtle/N-Triples/N-Quads/TriG already produce. Cross-format ingestion of the same logical RDF triple now produces byte-identical atoms. Pre-existing `FilterEvaluator.CompareEqual` wrap-vs-unwrap equality bug brought into ADR scope and fixed; `FILTER(?o = "literal")` now normalizes lexical form + lang tag + datatype per SPARQL spec. 14 cross-form tests in `CrossFormCanonicalizationTests` + 38 unit tests in `LiteralFormTests` validate H1-H4. Full suite 4,515 / 0 failed / 6 skipped.** Previous: [Mercury 1.7.72](#1772---2026-05-17) — **fix: `GetLexicalForm` skips escaped quotes; CONTAINS/STRSTARTS/UCASE/LCASE no longer truncate literals at `\"`**. `BTreeFile` extracted to `Mercury.Runtime` alongside `PageCache` (relocated, namespace `SkyOmega.Mercury.Runtime`, visibility `public`). The four concrete index classes (`TemporalQuadIndex`, `VersionedQuadIndex`, `ReferenceQuadIndex`, `MinimalQuadIndex`) now own only the B+Tree algorithm + key/entry layouts; FileStream + mmap + page allocation + metadata header are delegated. ~600 lines of boilerplate eliminated. 592 Storage tests + 4454 total Mercury tests green. Production substrate continues to be validated by 1.7.57's **three paired measurements on the same substrate generation**:
- [cycle 10 Phase 3 r4](docs/validations/cycle10-phase3-r4-21b-2026-05-12.md) at 21.3 B **full** Wikidata in 23 h 57 m end-to-end (2026-05-13)
- [truthy r1](docs/validations/truthy-r1-2026-05-14.md) at 8.17 B **truthy** Wikidata in 14 h 13 m end-to-end (2026-05-14)
- [WGPB step C](docs/validations/wgpb-step-c-2026-05-16.md) at ~150 M **2018 reduced-truthy** Wikidata in 4 m 30 s end-to-end + 849/850 WGPB queries in 4 m 43 s (2026-05-16) — the apples-to-apples measurement vs published WGPB/MillenniumDB numbers

Plus the **complete WDBench paired matrix** (5 categories × 2 substrates, 5,316 queries) — now synthesized into the [aggregate distribution table](docs/validations/wdbench-aggregate-distribution-2026-05-16.md) with publication-grade percentiles (median 69 ms full / 62 ms truthy; p99 ≈ 52 s; 52.2 % completion rate; **0 failed**). Cumulative **0-substrate-failure discipline across 8,564 unique query × substrate executions** on the 1.7.x line (cycle 8 1,199 + cycle 9 1,199 + cycle 10 r4 full matrix 2,658 + truthy r1 full matrix 2,658 + WGPB step C 850). Run `mercury --version` to confirm.

## What's Next

**Sky Omega 1.7.x** — cycle 10 Phase 3 r4 (full) + truthy r1 + WGPB step C production validations **complete** as of 2026-05-16. Three paired measurements on the same 1.7.57 substrate generation across three Wikidata-derived datasets: full (2026-04-03), truthy (2026-05-08), and 2018-reduced-truthy (WGPB filtered). Plus the complete WDBench paired matrix (all 5 categories × full + truthy substrates = 5,316 queries) and WGPB's 850 queries on the 2018 substrate. **Cumulative substrate discipline: 0 substrate failures across 8,564 unique query × substrate executions on the 1.7.x line** (cycle 8 + cycle 9 + cycle 10 r4 + truthy r1 + WGPB step C; 1 query rejected as malformed SPARQL source data — correctly identified by the parser). The three-substrate paired record is publication-ready for external Wikidata-community comparison vs QLever, Virtuoso, Blazegraph, MillenniumDB published numbers. Two paired 21.3 B + 8.17 B measurements on the same 1.7.57 substrate generation. The full-Wikidata measurement is the substrate-capability claim; the truthy-subset measurement is the apples-to-apples companion vs published WDBench / QLever / Virtuoso numbers (which run truthy). Trigram-phase finding: entries ratio truthy/full = 90.7 % at triple-count ratio 38.3 % = ~2.4× more literal-density per triple in truthy → trigram-phase prediction needs literal-volume scaling, not triple-count scaling (dump-date confounder noted: truthy 2026-05-08, full 2026-04-03). See [truthy r1 validation](docs/validations/truthy-r1-2026-05-14.md).

**Sky Omega 1.7.x — original cycle 10 r4 narrative** — Substrate at 1.7.57: ADR-034 SortedAtomStore for Reference (since 1.7.30), ADR-037 pipelined spill (1.7.50), 1.7.49 cleanup hook, **ADR-038 merge-phase read-side** (B1 prefix-compress intermediate chunks 1.7.52 + B2 frontier readahead + sidecar 1.7.52/1.7.54), **ADR-039 BBHash MPHF** over the sealed atom set (1.7.55 with `MaxLevels`=40 + dense final-level fallback), **MPHF instrumentation** (per-level events + dense-fallback + start/complete summary, 1.7.56), and the **listener wire-through fix** at `QuadStore.RebuildMphf` (1.7.57). Cycle 10 r4 21.3 B Wikidata Reference + Sorted bulk-load + rebuild **23 h 56 m 50 s end-to-end** (vs cycle 9's 35 h 35 m on 1.7.50, **−11 h 38 m / −32.7 %**). Phase breakdown: parse 9 h 17 m (cycle 9 parity), merge 2 h 41 m, MPHF construction **54 m 29 s** (first instrumented production-scale measurement on 4.005 B atoms — 25 levels, 0 dense fallback, placement_ratio held at 0.6065 = BBHash theoretical for γ=2.0), GSPO drain ~1 h 38 m, GPOS rebuild 55 m 27 s, Trigram rebuild 8 h 30 m 30 s. Final substrate ~2.1 TB on disk; MPHF blob 1.75 GB + idx table 16.0 GB are the new ADR-039 line items.

Cumulative optimization story (Phase 6 → cycle 10 r4, **measured-vs-measured, four completed 21.3 B runs**): **85 h → 24 h, −71.8 %** wall-clock reduction across the substrate's trajectory. Algorithmic (ADR-034 Hash → Sorted), architectural (ADR-037 pipelined spill + ADR-038 readahead + ADR-039 MPHF), and avoiding-work (prefix compression, FD pool, cleanup hook, B1 chunk-side prefix compression) shapes compounded.

**Cycle 10 retrospective** — three abort/retry attempts before the clean r4 run: 1.7.52 int32 overflow in `BBHashBuilder` at ~4 B atoms (fixed 1.7.53 via `SkyOmega.Bcl` long-indexed structures), 1.7.54 BBHash non-convergence after 24 iterative levels (fixed 1.7.55 via MaxLevels 24→40 + dense fallback), 1.7.55 Claude deployed 1.7.56 mid-run causing `FileNotFoundException` at MPHF construction when lazy-loaded `SkyOmega.Bcl 1.7.55` vanished from disk (recovered via `--rebuild-mphf`, then full r4 retry on 1.7.57). The deploy-during-running-CLI mistake is now memorialized as a hard discipline rule in `feedback_no_deploy_during_long_running_process.md`. Three follow-ups characterized as deferred at cycle 10 r4 writing closed out during the Phase 8 Tier 1+2 batch on 2026-05-16: **ADR-041** cleanup-on-exception shipped 1.7.58 (third orphaning occurrence triggered the fix); **`ExternalSorter` FD pool integration** retracted as false alarm — code review confirms the pool IS engaged on the trigram-drain path via `ExternalSorter.ChunkReader.RefillBuffer → _pool.Get(_path)`, and the 8,192 FD count was the pool running at its 8K cap with LRU eviction as designed; **ADR-040** readahead memory adaptive sizing shipped 1.7.63 (Parts 1+4) and 1.7.64 (Parts 2+3).

Cycle 10 r4 production validation: [docs/validations/cycle10-phase3-r4-21b-2026-05-12.md](docs/validations/cycle10-phase3-r4-21b-2026-05-12.md).

**Sky Omega 1.8.0** — **cognitive-layers entry point** per the amended [version-line model](docs/roadmap/production-hardening-1.8.md) (2026-04-26). Substrate hardening closes within 1.7.x: Phases 1-6 (ADR-028/029/030/031/032/033) complete 2026-04-26; Phase 7c performance rounds shipped through 1.7.57 (ADR-037 pipelined spill, ADR-038 merge-phase read-side, ADR-039 BBHash MPHF); Phase 8 Tier 1+2 close-out shipped 1.7.58-1.7.64 on 2026-05-16 (ADR-040 readahead adaptive, ADR-041 cleanup-on-exception, ADR-042 MPHF construction adaptive, WDBench aggregate distribution, N-Triples parser characterization). 1.8.0 marks the substrate-complete / cognitive-layers-begin boundary, not a production-hardening release.

**Sky Omega 1.8.0+** introduces cognitive layers on top of the three substrates: **Lucy** (deep semantic memory), **James** (orchestration with pedagogical guidance), **Mira** (surface/interaction layer), and **Sky** (agent surface integrating all three). The three substrates — **Mercury** (RDF storage), **Minerva** (LLM inference, BCL-only, in 1.7.x development), and **DrHook** (runtime observation; engine BCL-only rewrite queued as the first 1.8.x substrate-discipline task post-cognitive-entry) — carry the cognitive layers.

---

## [1.12.0] - 2026-12-24

**A program that hangs is diagnosed, and a query's mistake is told.** See [docs/releases/1.12.0.md](docs/releases/1.12.0.md).

### Added

- DrHook: `drhook_threads`, every thread at a stop with its stack, the lock it waits for and who holds it, and a deadlock told as one (ADR-018, finding 148). `drhook_locals` and `drhook_expand` take a thread and a frame.

- DrHook: `drhook_attach` without a source line halts the program at once. `hitMode` counts at least, or every Nth. Conditions know texts, `null` and the exception in flight. Arrays of any rank are expanded. A stop names its thread.

- DrHook: a launch whose runtime never answers is made once more, and `launchedAgain` says so (finding 146).

### Changed

- Mercury: an undeclared prefix is an error wherever the name stands, and nothing is run (ADR-056 D2, revised). A cast needs `PREFIX xsd:`. `text:match` needs no declaration.

- Mercury: a function it does not have is an error when a row reaches it, `xsd:date(…)` as a cast among them.

- The tools run on the newest released .NET installed, from .NET 10 up (ADR-011). SDK 11 builds the repository, and SDK 10 still can.

- DrHook: `policy.hitCount` is an object in every reply, and counts the hits where the condition holds. An unknown `phase`, `suspend` or `hitMode` is refused. `drhook_locals` at a Pause stop needs a thread.

- DrHook: `drhook_stop` and `drhook_detach` answer `debuggerLost` for a target that does not answer within 15 s, and `drhook_snapshot` says `notAnswering` after 10 s.

- `install-tools` installs the version it has just built, from its own directory alone.

### Fixed

- Mercury: a declared prefix was not known inside an aggregate or `HAVING`; an escaped character in a name was not understood in `FILTER`, `VALUES` or `GRAPH`, nor a letter past ASCII in `FILTER`; a cast was known by the prefix `xsd:` and not by its IRI; a comment between two `HAVING` conditions dropped those after it. Each gave a wrong answer with no error.

- Mercury: a grouped query evaluated its `SELECT` expressions for every row before grouping as well.

- DrHook: a call on a target that had ended, or a breakpoint set in a running one, could crash the debugger (findings 140, 141). A refused detach is asked again (finding 142). A lost debugger could crash its process on Windows.

- DrHook: a function breakpoint is found by the name one would write, with every overload. A source file is named from its end, by whole path parts, in either slash. A tool that finds nothing says why (finding 145).

- DrHook: a snapshot could cost another debugger its session on .NET 11 (finding 143). The target's .NET version is the runtime it has loaded (finding 144). .NET's files of a program that DrHook ended are deleted (finding 147).

## [1.11.0] - 2026-12-22

**DrHook: what the target's collections did, and a getter that never returns.** See [docs/releases/1.11.0.md](docs/releases/1.11.0.md).

### Added

- DrHook: a monitor beside every debug session (ADR-019). `metrics.gc` says what the target's garbage collections did since the previous reply, `waitedOnDebugger` what the debugger itself held up, and `monitor` in the launch and attach replies whether it runs. A reply at a stop comes up to 300 ms later.

- DrHook: a getter that does not return within 10 s is reported with where it is stuck (ADR-020). It is aborted, or held and told in `heldEvaluation` with the ways on. A breakpoint of another thread meanwhile is told in `passedOver`.

- DrHook: `notAvailable` marks a variable that optimized code no longer keeps.

### Changed

- DrHook: `drhook_attach` holds its target until the breakpoint is set, and reports a `Debugger.Break()` of the target's own as a stop. It waited 5 s first, and the target's work meanwhile was missed (finding 135).

- DrHook: with an evaluation held, `drhook_stop` kills a launched target and says why; for an attached one `drhook_stop` and `drhook_detach` are refused.

### Fixed

- DrHook: a session ended while a step was unfinished crashed the debugger worker, or left an attached target halted (finding 137).

- DrHook: a session whose getter did not return could crash the debugger, or leave the target frozen, at its end (finding 138).

- DrHook: a step in an optimized module ends on the next line (finding 136), and a step that another stop interrupts is not said to be complete.

- DrHook: the stack goes on below native code; a stop in a callback showed the callback alone.

- DrHook: in optimized code one parameter that is no longer kept hid every parameter after it.

- DrHook: the end of a killed target is not recorded as an anomaly when it is told late.

## [1.10.3] - 2026-12-21

**Mercury: a store by its name, and mercury-mcp where Unix sockets are refused.** See [docs/releases/1.10.3.md](docs/releases/1.10.3.md).

### Added

- Mercury: `mercury --list` names the stores in the stores' directory, and says which are in use. On Linux and macOS a link there gives a store elsewhere a name.

- Mercury: `mercury --store <name> --create` makes a store that does not exist, without asking.

- Mercury: `mercury-mcp --no-pipe` makes no attach socket, for a launcher whose sandbox refuses one (ADR-068 D3, amended). MCP and HTTP serve as before; `mercury --attach` does not reach that server.

### Changed

- Mercury: `mercury --store <name>` asks before it makes a store that does not exist. With its input redirected it ends with exit 1, unless `--create` is given: a script that makes a named store gives it. `mercury -d <path>`, the default store, mercury-mcp and mercuryd make theirs as before.

- Mercury: a bare name after `mercury --attach`, or after `:attach` in the REPL, is a store's, where it was a pipe's. A pipe is given by its full name, with its directory.

### Fixed

- Mercury: `mercury --attach <name>` reached no server but the default store's, since each server's socket is named by its store's full path.

- Mercury: a store in use is refused with the command that attaches to its server, and an attach socket that is refused is named in mercury-mcp's error, with `--no-pipe`.

## [1.10.2] - 2026-12-21

**DrHook: a step runs to the next line. Mercury: mercuryd says which .NET it runs on.** See [docs/releases/1.10.2.md](docs/releases/1.10.2.md).

### Added

- Mercury: `systemctl status mercuryd` shows mercuryd's version with its commit, and the .NET it runs on with its directory. What mercuryd says as it starts has a `Runtime:` line on every platform.

- DrHook: `drhook_break_source` and `drhook_break_list` say where a breakpoint is: `boundLine` when it binds to a later line, `pending` when no loaded module names the file. A session that ends with one unbound names it in `neverBound`.

### Changed

- Mercury: mercuryd's systemd unit is `Type=notify` with `TimeoutStartSec=infinity` (ADR-065 Q6, revised). `systemctl start` waits until mercuryd serves, and fails when the start fails. Copy the unit after the tools are installed: an earlier mercuryd stays `activating` under it.

- DrHook: `drhook_step_over` and `drhook_step_into` run to the next line of the user's code, where they moved one IL instruction (finding 127).

- DrHook: `drhook_break_clear` takes `all`, ignores case, and refuses any other category it does not know; it said "cleared" and cleared nothing. Refused with the reason: a step or a capture at a Pause stop, a pause at any stop, and a source breakpoint after the last statement of a loaded file.

### Fixed

- Mercury: the attach server flushes once per answer. It flushed after every write, about 1,800 for an answer of 300 rows; on Windows a session of 400 such answers took 49.7 s beside the other tests, and takes 0.29 s.

- DrHook: a removed breakpoint stops the session no more (finding 126).

- DrHook: a target left running is watched, so a logpoint logs and the target runs on; a stop for the operator is held until the next request.

- DrHook: an unhandled exception stops the session though an exception breakpoint is armed that does not match it.

- DrHook: every kind of breakpoint has its id from one sequence, and `drhook_break_remove` and `drhook_break_clear` read the engine's lists.

- DrHook: the responses carry the target's working set, private bytes and thread count, as DRHOOK.md says.

## [1.10.1] - 2026-12-15

**Mercury: an attached mercury writes every answer.** See [docs/releases/1.10.1.md](docs/releases/1.10.1.md).

### Fixed

- Mercury: `mercury --attach` took a table row ending in "> " for the server's prompt: a cell holding an IRI or a typed literal is followed by a space. It wrote the rest of the table with the next answer, and at the end of its input it detached with the last answer unread, and ended 0; at a terminal every answer after such a table came one command late. The client writes what the server answers as it comes now, and sends each line of its input as it reads it, the two at once. At the end of its input it detaches and writes what comes until the server closes the session. It looks for no prompt. A session the server ends ends the client at once, with "Error: The server ended the session.". Found by sky-omega on omega; in the client since 1.3.6.

- Mercury: a pipe server's stop that came after a client connected, and before the server waited for the next one, left the instance made for the next connection: a client still reached the stopped server, and on Linux and macOS its socket stayed. A test left `CoreFxPipe_mt-…` in the temporary directory on every run. The server disposes that instance when it stops waiting.

### Removed

- Mercury: `PipeClient.SendCommandAsync`, which waited for a prompt on a line of its own. No Mercury server sends one, and only a test called it.

## [1.10.0] - 2026-12-14

**Mercury: a server for each individual's store, reached by its store. DrHook: only an unhandled exception stops a session by default.** See [docs/releases/1.10.0.md](docs/releases/1.10.0.md).

### Added

- Mercury: `mercury-mcp --store <name>` opens `<stores>/<name>`, and with none the default store, `mcp` ([ADR-068](docs/adrs/mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md) D2). A second individual's server takes a port of its own with `--port`, such as 3040 (D4).

### Changed

- Mercury: a store's attach socket is `<store>/mercury.sock` on Linux and macOS, whichever tool serves it. It replaces mercury-mcp's `$TMPDIR/CoreFxPipe_mercury-mcp` and mercuryd's `<store>/mercuryd.sock`. A store path too long for a socket fails the start and names the path; nothing falls back to `TMPDIR`. On Windows the pipe is `mercury-<full path of the store>`, and a server whose pipe name is taken fails at its start (D3, amended 2026-12-14 after two stores named `kb` shared one pipe). `mercury --attach` with `--store` or `-d` reaches that store's server, mercury-mcp or mercuryd; alone, the default store's. Tools of 1.9 and 1.10 do not find each other's servers.
- Mercury: attaching makes nothing: `MercuryPaths.Store` no longer makes the store's directory. mercury-mcp prints "Ready." once its endpoints have started.
- DrHook: with no exception breakpoint armed, only an unhandled exception stops a session; `drhook_break_exception` asks for the others, and `drhook_break_clear` returns to the default (finding 121).
- CI: the DrHook hang watcher runs on the Linux runners too, with gdb; the macOS runners run at most two test modules at once.

### Fixed

- Mercury: an update or an ASK typed to an attached mercury was answered, and then mercury waited without end: the answer did not end its last line, so the prompt after it was never read. Present since 1.9.0.
- Mercury: a bulk load's merge deleted its chunks while a read-ahead worker could still hold one open, which Windows refuses (CI 46351638178).
- DrHook: every `drhook_kill` reported a `WorkerSilentBreak` anomaly for a stop parked when its target had ended (finding 122). On Linux, a process reaped between the open and the read of its `/proc` stat is read as ended. The exit-delivery bound comes to a verdict on a machine where every slice of the wait is late ([ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md) 6.8).

## [1.9.1] - 2026-11-30

**Mercury: a store's host watches no directory. Tools: an install refuses while a Sky Omega tool runs.** See [docs/releases/1.9.1.md](docs/releases/1.9.1.md).

### Changed

- Tools: `install-tools.sh` and `install-tools.ps1` refuse while a Sky Omega tool runs from the tools' store or the repository's `bin/`: they name each process and how to stop it, and exit 1 with nothing cleaned, built or installed. CLAUDE.md, the tools tutorial and the [mercuryd runbook](docs/operations/runbook-mercuryd-linux.md) give the order: stop, install, start.

### Fixed

- Mercury: the host of mercuryd and mercury-mcp read `appsettings.json` from the working directory and watched that directory and every one below it. As a systemd unit, whose working directory is `/`, mercuryd held 65,118 of its user's 65,536 inotify watches on elite and listened 80 s after its store was open. `StoreHost.CreateBuilder` builds the host with no configuration, and its content root is the tool's directory ([ADR-065](docs/adrs/mercury/ADR-065-mercuryd.md) Step 7).
- DrHook: the exit-delivery bound (2 s) counted a stall of the waiting thread, so a wait could call the debugger lost before an exit on its way (CI 46166330861, macOS x64). A stall only delays the verdict now ([ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md) 6.8).

## [1.9.0] - 2026-11-28

**Mercury: mercuryd, one store served by one process until it is stopped, as a service. DrHook: every session runs in a debugger worker of its own, and drhook-mcp discards one that hangs or loses its debugger.** See [docs/releases/1.9.0.md](docs/releases/1.9.0.md).

### Added

- Mercury: `mercuryd` (`SkyOmega.Mercury.Daemon`), one named store served until it is stopped: SPARQL over HTTP on the `--listen` addresses (default localhost) and port 3032, updates unless `--read-only`, and its REPL on an attach socket ([ADR-065](docs/adrs/mercury/ADR-065-mercuryd.md) Step 4). It has Windows service support, not yet run as a service (Step 9). `install-tools.sh` and `install-tools.ps1` install it; `src/Mercury.Daemon/Service/mercuryd.service` is the systemd unit, and [the Linux runbook](docs/operations/runbook-mercuryd-linux.md) installs, checks, stops, upgrades and removes it (Steps 7 and 10).
- Mercury: `mercury --attach` with a store given attaches to the mercuryd that serves it, without opening the store (ADR-065 Step 5).
- Mercury: the SPARQL endpoint listens on several addresses, one port (ADR-065 Step 3). `SparqlHttpServer.BaseUri` became `BaseUris`.
- Mercury: `SERVICE` works from every tool, through one executor per process. A call waits at most 5 s to connect and 100 s for its answer; `--service-connect-timeout` sets the first (ADR-065 Step 6, [ADR-066](docs/adrs/mercury/ADR-066-a-write-waits-for-the-reads-in-progress.md) D5).
- Mercury: JSON-LD keeps a context's base direction, and a term's; with the `rdfDirection` option a string with a direction is an i18n literal or a compound literal (W3C toRdf `tdi13`).
- DrHook: `drhook-worker`. Every session runs in a debugger worker of its own, which drhook-mcp starts for the session, relays its tools to, and asks to exit at its end; drhook-mcp loads no debugger ([ADR-016](docs/adrs/drhook/ADR-016-debugger-resilience-and-recovery.md) 6.7). The 25 tools and their results are unchanged. The next session may run on another .NET runtime version without a reconnect (finding 115).
- DrHook: drhook-mcp asks its worker for health every 5 s while a request runs. A request unanswered for 5 s, or debugger work past 30 s, marks the worker suspected, and it is discarded: an owned target still running under the same identity is ended through the operating system, a borrowed one is left, and the pending call is answered with `workerDiscarded` and the reason (ADR-016 6.8). Anomalies `WorkerSuspected`, `WorkerDiscarded`, `TargetLeftHeld`.
- DrHook: the engine calls its debugger lost when the target has ended and mscordbi delivers no `ExitProcess` within 2 s (`ExitNotDelivered`), where a wait ran out its budget of up to 2 minutes before (ADR-016 6.8).
- DrHook: `journal.ndjson` beside the rendezvous socket: every discard, every kill of an owned target after a discard, and every `drhook_kill`, written to disk before the act, bounded at 4 MB (ADR-016 6.9).
- DrHook: Windows' exit request. `drhook_stop` of a launched target on Windows sends CTRL+BREAK to the target's own process group, by way of the target's console (ADR-016 6.4, finding 117). An attached Windows target has none and is left running at once, as before.
- DrHook: a CTRL+C or CTRL+BREAK passed on to a target is reported, as the `ConsoleControlEvent` anomaly (ADR-016 6.4).

### Changed

- Mercury: a write waits outside the store's lock, and reads go first. A close is a write: it waits for the reads in progress and closes under the write lock. A read or a write of a closed store says "The store is closed." (ADR-066 D1, D2).
- Mercury: a prune of a store that serves an endpoint is refused, and names `mercury --no-http`; the store is left as it was (ADR-066 D8).
- Mercury: a store pool has no disk budget unless `MaxDiskBytes` is given, as [ADR-008](docs/adrs/mercury/ADR-008-quadstore-pool-unified.md) specifies.
- Mercury: a start of the HTTP endpoint whose port is taken says "The port is in use.", on Linux, macOS and Windows alike.
- Mercury: the code mercury and mercury-mcp repeated is in `Mercury.Serving` and `Mercury.Hosting` (ADR-065 Step 2); the SPARQL and the Solid server share one listener lifecycle, `HttpListenerLoop`. mercury and mercury-mcp keep their options, defaults, output and log lines; mercury-mcp's log says where it serves SPARQL and its pipe.
- Mercury: a stop waits for the HTTP requests and pipe commands in progress, answering 503 meanwhile, and the HTTP loop writes each body with its length, closing the connection after it once the stop has begun.
- DrHook: an owned target still running after its exit request is left running and reported (`targetLeftRunning`, `TargetStuckAtDispose`), never killed as cleanup; `drhook_kill` with no session ends it after checking its identity. `drhook_kill` stops the target before it kills it (ADR-016 6.2, 6.3).
- DrHook: `ControlCTrap` answers `S_FALSE`, so a CTRL+C or CTRL+BREAK reaches the target, as it does without a debugger (ADR-016 6.4, finding 112).
- DrHook: a detach synchronizes the target before the callback pump closes, and the pump continues every callback until the debugger has detached (ADR-016 6.6).

### Removed

- Mercury: `mercury --attach cli` and its pipe `mercury-cli`, `MercuryPorts.CliPipeName` (ADR-065 D7); `DiskBudgetFraction`.

### Fixed

- Mercury: `BNODE(label)` gave every row of a `BIND`, and every later query, the same node, so two updates that each minted `BNODE("a")` wrote to one node; `GROUP BY` gave every group the same node; concurrent queries split a row's node. It is one node per solution, numbered once in the process. Two `BIND`s in one group are two solutions, so two `BIND(BNODE("a") AS …)` there give two nodes, where they gave one; SPARQL leaves that case open.
- Mercury: a failed `SERVICE SILENT` answered the empty multiset and removed every solution it was joined with; it answers one solution with no bindings (SPARQL 1.1 Federated Query §2.3). A `SERVICE` call carries the query's cancellation, and `SILENT` hides only the endpoint's failures, not the query's own (ADR-066 D3, D4, D7).
- Mercury: a store could not be made where less than about 16.7 GB was free ("Insufficient disk space for CreateNamedStore"): the automatic budget counted the sparse files' lengths.
- Mercury: a stop could fault the accept loop when the listener threw after it was stopped, and the dispose threw (CI, Linux arm64). A start that failed on one of its addresses had its exception hidden by the stop.
- Mercury: a start that failed let its exception out of `Main`, with the store open; it says why, closes the store and returns 1. `PipeServer.Start` spun forever on a pipe it could not make.
- Mercury: `MercuryPaths.Store` made a store in the current directory for a user whose data directory did not exist yet, such as a service's account.
- Mercury: on Linux, `TempPath.CleanupStale` took every live owner of a temporary directory for gone, and deleted directories in use.
- DrHook: a target that died during a mscordbi request left the debugger unusable until drhook-mcp restarted (finding 105). The worker is discarded, and the next session starts in a fresh one.
- DrHook: a borrowed detach of a busy target dropped a callback almost every time (finding 102); none is dropped in 1,200 detaches (finding 118).
- DrHook: on Windows a CTRL+BREAK to an attached target without a handler of its own did nothing (finding 112).
- DrHook: `drhook_processes` listed unrelated processes whose PIDs had a diagnostic socket left by a .NET process that ended; on Unix it lists a PID only while its process made the socket.
- DrHook: a continue that waits for the target ignored the worker's end, and drhook-mcp's own end discarded its workers and killed their owned targets (finding 116).

### Documentation

- ADR-065 (mercuryd) and ADR-066 (a write waits for the reads in progress) accepted and built: ADR-065 Steps 2 to 6, Step 7's repository part and Step 10 in part; ADR-066 Steps 1 to 6. ADR-067 (index pages written back lazily) proposed.
- ADR-016 6.2 to 6.9 built; findings 113 to 120. Finding 119, a Windows detach that closes one of the target's own handles, is mscordbi's, accepted with no change to DrHook, and reported as [dotnet/runtime issue 138451](https://github.com/dotnet/runtime/issues/138451).
- The W3C test data moved to rdf-tests `56076c0` and json-ld-api `fd4f7eb`.

### Known

- The selection query of a prune waits for Martin (ADR-061 P4); the live memory store's TGSP disagrees with GSPO in 251 entries (ADR-061 LQ5), and the store is not rebuilt or pruned until a rule for each difference is decided.
- Mercury: a write can wait without bound while reads keep overlapping (ADR-066 R4, accepted; [docs/limits](docs/limits/a-write-can-be-starved-by-reads.md)). A stop waits for a query's SERVICE calls, up to 105 s: mercury-mcp's stop, mercuryd's and the CLI's exit (R3, [docs/limits](docs/limits/a-stop-waits-for-a-querys-service-calls.md)). On Windows the HTTP endpoint's stop can take a finished response from a client that has not read it ([docs/limits](docs/limits/http-stop-resets-keep-alive-connections-on-windows.md)).
- DrHook on Windows: a detach can close a handle the target made just before it, 30 of 40 detaches in probe 119 (finding 119). A program that must keep running after a detach may then fail on that handle.
- DrHook: a borrowed target whose worker is lost cannot be released. On Linux and macOS it stays frozen and cannot be attached again until it restarts; on Windows it ends with the worker (ADR-016 6.5, finding 106).
- DrHook: ADR-016 Step 7's documents are not done: DRHOOK.md, ADR-007, ADR-008 and the tools' descriptions do not yet say what 6.2 to 6.9 changed.
- Two DrHook tests failed once each in CI and passed on the next push: `CallbackPumpTests.ExitProcess_WithinTheBound_IsProcessExited_AndNoLossIsCalledAfterIt` on macOS x64 (run 46166330861, a stall past its 2 s bound, inferred) and the integration test `AttachAndOwn_MtpTarget_BriefWork_NaturalExit` on Windows arm64 (run 46144451709, an exception stop the record does not name; the test now names it).

## [1.8.44] - 2026-11-20

**Mercury: the store keeps when it memorized and when it forgot, and Cognitive SPARQL asks about both. DrHook: a stop detaches first; a Windows launch attaches in time.** See [docs/releases/1.8.44.md](docs/releases/1.8.44.md).

### Added

- Mercury: Cognitive SPARQL. `MEMORIZED [?t] [SINCE a] [BEFORE b]` and `FORGOTTEN [?t] [SINCE a] [BEFORE b]` after a triple pattern, and `INCLUDING FORGOTTEN` after a query (ADR-061 P6). Errors on a property path, inside `SERVICE`, and on a store that keeps no times.
- Mercury: `QuadStore.QueryMemories`, the memories with their two times, with the bounds of the words; `ResultEnumerator` and `ResolvedQuad`, what `QueryCurrent` returns on every profile (ADR-061 P7, ADR-062 D6).
- Mercury: `mercury.log`, kept by `mercury` and `mercury-mcp` beside the stores: runs, stores opened, log replays, and every warning and error a store reported (ADR-061 M7).
- Mercury: a Minimal store takes session writes, with a log, soft deletes and each fact's version (ADR-064).

### Changed

- Mercury: no writer states a time. `AddCurrent` and `DeleteCurrent` and their batched forms read the store's clock; a log written by an earlier version replays as written (ADR-061 P7).
- Mercury: there is one way to prune: what is remembered is copied with its memorized times, and nothing forgotten (ADR-061 D12). The CLI refuses `--history`.
- Mercury: under `INCLUDING FORGOTTEN` and with `FORGOTTEN`, a graph variable ranges over every graph that holds a period (ADR-061 P3).
- Mercury: a Cognitive store that cannot apply a committed write stops with `CommittedWriteNotAppliedException` and closes without a checkpoint (ADR-061 P2).
- Mercury: a Graph entry is the quad, the child pointer and the version, 44 bytes; a Graph store has no TGSP; a Graph or Minimal store in the earlier layout is refused at open (ADR-064). A Reference store that holds its load refuses a second one.
- Mercury: every index read goes through one cursor (ADR-062).
- Mercury: the documents say memory time in place of "bitemporal"; the `lucy` skill and `MERCURY.md` use the words, and an agent writes no time of its own (ADR-061 P8).

### Removed

- Mercury: `AS OF`, `DURING` and `ALL VERSIONS` (syntax errors now); `Add` and `AddBatched` with stated times, `Retract`, `RetractBatched`, `QueryAsOf`, `TimeTravelTo`, `QueryChanges`, `QueryEvolution`, `Query(TemporalQueryType…)`; `TemporalQueryType`, `HistoryMode`, `PruneOptions.HistoryMode`, `TransferOptions.HistoryMode`; the made-up times and legacy members of `ResolvedTemporalQuad`; the index page cache.

### Fixed

- Mercury: an index file that outgrew its first size was not mapped again, and the next page access died with `AccessViolationException`; a page cache without a lock gave concurrent readers each other's pages (ADR-063).
- Mercury: a Cognitive index rebuild read only the default graph, kept what the targets held, and could write a retracted entry as remembered. It now compares first and refuses on a difference (`c3b6025`).
- Mercury: a Graph store's recovery applied an assert or retract again; its log holds the decided change (ADR-064).
- Mercury: the statistics of a Cognitive store read the clock; they read what is remembered.
- DrHook: `drhook_stop` resumed a launched target with its breakpoints active before SIGTERM, which could hang every later attach in the process (finding 110). It detaches first.
- DrHook: on Windows a launch could attach after Main had started, so an entry breakpoint missed calls (finding 111).
- DrHook: the dashboard on a narrow terminal kept the namespace and lost the method; `drhook-viz-console` printed console chunks with an empty line after each.

### Documentation

- ADR-062's and ADR-064's steps are built; their Completed status is Martin's review. ADR-061 P0 to P3 and P5 to P8 are built, P4 but for its selection query; P9 waits for LQ5.
- Findings 103, 106, 110, 111, 112 (ADR-016 Steps 3 and 5). The test machines runbook: a test machine gets commits, never patches.
- Two documents described an MCP tool `mercury_prune` and two a `mercury prune` command; neither exists, and they say so now.

### Known

- The selection query of a prune waits for Martin (ADR-061 P4); a prune does not report a disagreement between indexes (I19).
- The live memory store's TGSP disagrees with GSPO in 251 entries (ADR-061 LQ5); the words never read TGSP, and the store is not rebuilt or pruned until a rule for each difference is decided.
- A `mercury-mcp` older than 1.8.44 does not know the words the `lucy` skill now uses.
- A target that dies during a mscordbi request leaves the DrHook debugger unusable until the MCP server restarts (finding 105).
- DrHook on Windows: a borrowed detach can leave the target held (4 of 200 sessions on omega-windows, findings 102 and 112), and a CTRL+BREAK to an attached target without a handler does nothing, since DrHook answers `ControlCTrap` with `S_OK` (finding 112).

## [1.8.43] - 2026-11-14

**DrHook: a view shows the target's state as it is now, to the end. Mercury: a store has one clock; a write is decided once.** See [docs/releases/1.8.43.md](docs/releases/1.8.43.md).

### Added

- DrHook: a debug-state snapshot is published when a resumed target has run for 250 ms without stopping, and when the target exits or the debugger is lost. The wire's `session` has an optional `exit` field that says how the target ended.
- DrHook: `drhook_stop`, `drhook_detach` and `drhook_kill` emit the reason they were given into the debug-state stream.
- Mercury: `StorageOptions.Clock`, a `TimeProvider`: the one clock every memorized and forgotten time, `NOW()` and a current read use (ADR-061 P0).
- Mercury: four log records that begin, end, remove and continue a period (ADR-061 P1).

### Fixed

- DrHook: the dashboard showed the last stop while the target ran and after it exited. Its title now reads `Running`, `target exited with code 3`, or `last: Stopped: Breakpoint` after a session ended at a stop.
- DrHook: `DebugStateServer.Stop` dropped what its publisher had not yet sent; it sends it, for at most the send timeout.
- DrHook: the dashboard's braid pane puts the lifecycle events between two hypotheses on one line with counts, so module loads no longer push the hypotheses out of it.
- DrHook: the dashboard's console pane shows the target's output as lines, each led by its stream; it showed pipe chunks with an empty row after each.
- Mercury: the single-write path read the clock twice, once before the write lock; it reads once, under it.
- Mercury: a fact memorized and forgotten inside one clock reading leaves no entry; a fact forgotten and memorized again inside one reading keeps its period; a fact told again while remembered adds no index entry.

### Changed

- Mercury: an update counts a quad when it changes whether the quad is remembered; `INSERT DATA` of remembered facts reports 0. `AddCurrent` and `AddCurrentBatched` return whether the fact became remembered.
- Mercury: a write to a Cognitive store puts log records in `wal.log` that 1.8.42 does not know. 1.8.42 refuses to open a log that still holds one, and opens the store after a clean close (read from the code, not run across versions).

### Documentation

- ADR-061 is Accepted, with a plan of ten steps (P0 to P9); P0 and P1 are built. The words it decides are not built.
- DRHOOK.md and ADR-012: when snapshots are published, `session.exit`, the dashboard's title, braid and console.

### Known

- Two Mercury tests (`QuadStoreTests.QueryEvolution_DeletedTriple_IsVisibleWithClosedInterval`, `QueryEvolution_MixedDeletedAndActive_ShowsAll`) fail on a machine where an add and a delete fall in the same millisecond; on zbook in 5 of 6 runs. They passed on omega and in CI.
- A target that exits while no tool call waits for it is shown as `Running` until the next tool call.
- `drhook-viz-console` prints console output as the chunks arrive.
- The views were not run by hand on Windows or macOS in this release.

## [1.8.42] - 2026-11-14

**DrHook: the views are tools that wait for a session and show it from its start. Mercury: `NOW()` is one value per query; date arithmetic.** See [docs/releases/1.8.42.md](docs/releases/1.8.42.md).

### Added

- DrHook: `drhook-viz-tui` and `drhook-viz-console` are global tools (`SkyOmega.DrHook.Viz.Tui`, `SkyOmega.DrHook.Viz.Console`), installed by `tools/install-tools.sh` and `.ps1`; both answer `--version`.
- DrHook: a view outlives a session. The dashboard always waits for a session and for the next one; the console view does with `--follow`. `DebugStateClientOptions.Reconnect` and `ReconnectDelay`.
- DrHook: a view that connects late is sent the session's most recent deltas (1,000 by default, `replayCapacity`) before its snapshot; `DebugStateServer.ReplayDropped` counts what fell off. A view that does not take the history within the send timeout is dropped.
- Mercury: date arithmetic in SPARQL: a dateTime or date plus or minus a duration, the difference of two dateTimes or two dates, durations compared by value (XPath 3.1's operators, as an extension).
- `poc/avalonia-term`: the AvaTerm terminal emulator, imported and renamed (`AvaloniaTerm.*`), the evidence for Mira ADR-004. Not in the solution.

### Fixed

- Mercury: `NOW()` is one value per query execution (SPARQL 1.1 §17.4.5.1); it was read at every call.
- Mercury: `TempPath.CleanupStale` no longer deletes a directory whose lock file is empty or does not parse; it is in use for 24 hours after it was created.
- DrHook: `drhook_launch` and `drhook_attach` emit the session's hypothesis into the debug-state stream; it never reached a view.
- DrHook: a snapshot published between a view's connect and its registration could miss that view; the join is one step now.
- DrHook: a view started with no session up says `no session (no socket at …)`; Linux reported "Cannot assign requested address".

### Changed

- Breaking for C# callers of Mercury's storage API: `ValidFrom` and `ValidTo` are `MemorizedAt` and `ForgottenAt`, and five attributes of the Cognitive entry carry the `Legacy` prefix (two on `ResolvedTemporalQuad`). Renames only: no behaviour changed and no stored byte moved.
- A connecting view receives deltas before its snapshot. The wire format is unchanged.

### Documentation

- Mira ADR-004 proposed: Omega, a terminal-first Mira application.
- ADR-061 rewritten around a memory's two times, its open decisions closed; ADR-062 proposed. Documents only: the words ADR-061 decides are not built.
- `time-is-not-identity-cookbook.md`; an article, "The smartest AI in the room got time wrong".

### Known

- The dashboard's six-row braid pane is crowded by module-load events, and its title keeps the last stop reason after a session ends.
- The views were not run by hand on Windows or macOS in this release.

## [1.8.41] - 2026-11-11

**Mercury: the W3C suite cannot lose a test silently; a literal is well-formed by one rule in every format. DrHook: a session's end and a failed launch say what happened; the snapshot gives stacks and thread states.** See [docs/releases/1.8.41.md](docs/releases/1.8.41.md).

### Fixed

- The N-Triples / N-Quads, Turtle and TriG parsers check a literal by one rule, `Rdf/RdfLanguageTag.cs`: a language tag is well-formed BCP 47 (RFC 5646), a base direction is `ltr` or `rtl`, and `rdf:langString` and `rdf:dirLangString` are never an explicit datatype (docs/divergence S1f).
- TriG reads a literal's datatype as an IRI, through one `ParseIri`; it took `_:b` and `[]`, and `"x"^^42` became `"x"^^`. Turtle rejects `^^` with no IRI in both literal paths. TriG reads whitespace and comments before `@` or `^^` and after `^^`, as Turtle does (S1g).
- The W3C format suites load the RDF 1.1 manifests beside the RDF 1.2 ones, which stopped including them at rdf-tests #396; 993 tests had stopped running.
- DrHook: `DebuggerError` is handled as documented: the session is marked lost and nothing is called on mscordbi after it.
- DrHook: a dead target that nobody has reaped is seen as exited (`DebugSession.TargetHasExited`).
- DrHook: every session end carries `targetExit`, the target's exit code or the signal that ended it.
- DrHook: a failed launch fails as soon as its target ends, reports `launchFailure` (step, reason, pid, exit, output) and reaps the target; on POSIX the program is looked up before anything is spawned.
- DrHook: `drhook_snapshot` captures collapsed stacks and thread states; the GC and contention counts work (the runtime provider was at Warning); HOTSPOT uses managed samples; the JSON is written without reflection.
- DrHook: every tool result is written with relaxed escaping, through one `OperatorJson.Options`.

### Changed

- The parsers reject documents they accepted before: an ill-formed language tag, another base direction, `^^rdf:langString`, a datatype that is not an IRI. Not yet run against a Wikidata dump (`docs/limits/language-tag-check-unrun-on-dumps.md`).
- `drhook_snapshot`'s `threadCount` is `sampledThreads`.
- W3C test data: rdf-tests `d01b141` → `202a74e`. The pin moves only in a commit that runs the suite against the new data (ADR-059 D6).
- CI: a weekly workflow runs the W3C suite against upstream's test data (`tools/check-w3c-upstream.sh --run`).

### Documentation

- ADR-059: the guard (D4) built, D6 added; 7 SPARQL 1.0 extended tests do not apply; 149 known failures.
- ADR-016 Steps 4 and 5: findings 104 and 105 on Linux x64 and the six CI runners; probe 106. Finding 107. ADR-017 proposed and accepted; findings 108 and 109.
- ADR-061 proposed: a fact's own times readable in SPARQL.

### Known

- A target that dies during a mscordbi request leaves the DrHook debugger unusable in its process until the MCP server restarts (finding 105); the worker process is not built yet.

## [1.8.40] - 2026-11-06

**Mercury: a killed store keeps its committed writes; the MCP tool's output parses back. DrHook: why a crashing target can disable the debugger.** See [docs/releases/1.8.40.md](docs/releases/1.8.40.md).

### Fixed

- A store killed after a commit keeps the write (ADR-058). `CommitBatch` and the single-write paths flush the atom store before the WAL commit that references it; `BTreeFile` records the transaction its saved count is exact for; the checkpoint saves atoms and counts before it truncates the WAL; at open, `HashAtomStore` takes records past a stale header, so no atom ID is reused, and a broken chain makes the store refuse writes.
- A damaged store refuses a batch before it writes the WAL.
- mercury-mcp keeps its own SIGINT and SIGTERM handlers until `Main` returns, so a SIGTERM during `Dispose` no longer ends it before the store is closed (ADR-058 Q7).
- `mercury_query` writes CONSTRUCT and DESCRIBE through the N-Triples writer and SELECT through the SPARQL TSV writer, so its output parses back.
- REGEX and REPLACE match with a one-second limit (`RegexMatchLimit`) instead of 100 ms. ADR-060 is Deferred.
- DrHook `DebugSession.Detach` accepts both gone-target codes, `CORDBG_E_PROCESS_TERMINATED` (0x80131301) and `CORDBG_E_OBJECT_NEUTERED` (0x8013134F), and reports `GoneTargetAlive` if the target is still running 500 ms later.
- Three races between a test and the thread it watches; a temporal test that assumed an add and a delete finish within a second.

### Changed

- `mercury_query`'s SELECT output starts with a `?var` header; no rows print the header and `0 result(s)`.
- CI: a push no longer cancels another push's run; a check that the solution lists every ADR; the solution lists all 99 ADRs.

### Documentation

- ADR-016 Steps 0–4 ran as probes 100–102 on omega, omega-ubuntu, omega-windows and the six CI runners: findings 100–105. The debugger worker process is decided (Step 5 proves it).

### Known

- A target that dies during a mscordbi request leaves the DrHook debugger unusable in its process until the MCP server restarts (finding 105).

## [1.8.39] - 2026-10-30

**Mercury: parsers read short reads and a byte order mark; one literal split; one writer per results format.** See [docs/releases/1.8.39.md](docs/releases/1.8.39.md).

### Fixed

- A document may begin with a UTF-8 byte order mark: `Utf8ByteOrderMark` is the rule, followed by N-Triples, N-Quads, Turtle, TriG, RDF/XML, JSON-LD, N3 Patch and SPARQL JSON results. A byte order mark after the start is still an error.
- TriG, RDF/XML and N3 Patch read through `Utf8DocumentReader`, which refills its lookahead and validates UTF-8; their own buffer layers are deleted. RDF/XML looped forever on a stream returning one byte per read, and read non-ASCII element names byte by byte; TriG failed such a stream; N3 Patch read UTF-8 as one character per byte.
- N3 Patch: a body starting with `%` or U+00A0 looped forever and is now a 400; `a` at the top level is `rdf:type`; an unterminated IRI or literal is an error.
- RDF/XML: text outside the root element, a second root, a stray end tag, a late document type declaration and a CDATA section outside the root are errors (XML 1.0 [1]).
- `StoredLiteral` is the one split of a stored literal, replacing fourteen. RDF/XML output cut a literal at an internal quote and turned `\n` into a line break; the full-text index stopped at an internal quote.
- SPARQL results: the HTTP endpoint and the SPARQL tool write through `SparqlJsonResultWriter`, `SparqlXmlResultWriter` and `SparqlCsvResultWriter`, and their own copies are deleted. CSV writes a literal's lexical form; TSV escapes in Turtle syntax; JSON escapes every control character.
- CONSTRUCT and DESCRIBE through the endpoint and the tool, and Solid GET, write through `RdfDocumentWriter`, so JSON-LD, N-Quads and TriG are what they are labelled. Solid's container Turtle is valid.
- `mercury-sparql --rdf-format` and `.rdf-format` accept all six format names.
- The attach-pipe client test, new in 1.8.38, deadlocked on Windows; it reads the whole command line before answering.

### Changed

- RDF/XML files with text or a second element outside the root no longer load.
- Endpoint JSON results are indented; CSV and TSV lines end with LF; Solid Turtle writes IRIs in full.

### Benchmarks

- The bzip2 speed comparison and the three `/tmp` measurement classes are BenchmarkDotNet benchmarks over a generated 50 MB fixture: `BZip2DecompressionBenchmarks`, `ConvertPathBenchmarks`, and the `bzip2-contention` subcommand.

### Tests

- New inline tests for each fix; each fails on the code before. Full suite on omega: 6,660 tests, 0 failed, 169 skipped; omega-windows: 6,660, 0 failed, 176 skipped.

## [1.8.38] - 2026-10-30

**Mercury: written text has no byte order mark; the pruning audit log is N-Quads.** See [docs/releases/1.8.38.md](docs/releases/1.8.38.md).

### Fixed

- No byte order mark in written text: SPARQL HTTP responses, Solid GET bodies, the JSONL metrics listener, the attach pipe (both ends), `mercury-turtle --output` and the pruning audit log. Each passed `Encoding.UTF8` to `StreamWriter`; each now uses the BCL default.
- The pruning audit log is written by `NQuadsStreamWriter`. The hand-written copy wrote `<_:b1> <<http://…>>` and literals with their escapes decoded.
- `mercury-turtle --output-format` reads the format name through `RdfEngine.DetermineFormatFromExtension`, so `rdf` and `jsonld` are accepted.

### Tests

- 11 new tests, each reading bytes; all fail on the code before. Full suite on omega: 6,616 tests, 0 failed, 169 skipped.

## [1.8.37] - 2026-10-30

**Mercury: one N-Triples and N-Quads parser and writer; N-Triples reads UTF-8; convert writes every format.** See [docs/releases/1.8.37.md](docs/releases/1.8.37.md).

### Changed

- N-Triples decodes UTF-8; it read each byte as a character, so `café` was stored as `cafÃ©`. Invalid UTF-8 is a parse error in N-Triples and N-Quads.
- Whitespace may separate a literal from its language tag or `^^`; N-Quads allows one statement per line; blank node labels are read by code point (`RdfNameChars`).
- N-Triples and N-Quads output is canonical: ECHAR for BS, HT, LF, FF, CR, `"` and `\`; `\uXXXX` only for the characters canonical form names; every other character as itself; lowercase language tags; `xsd:string` literals without the datatype.
- A named graph converted to N-Triples, Turtle or RDF/XML is a `NotSupportedException` naming the graph.

### Fixed

- One parser (`NQuadsStreamParser`) and one writer (`NQuadsStreamWriter`) for N-Triples and N-Quads, replacing two drifted copies of each: N-Quads refills mid-statement (a literal over about 6 KB was "Unterminated") and escapes `"` and `\` in literals.
- `ConvertAsync` writes every format (only N-Triples was written) and keeps graphs; `RdfDocumentWriter` is the one format-to-writer map, used by convert, `WriteTriples`, `WriteQuads` and the Turtle tool; `WriteQuads` writes one JSON-LD document, not two.
- RDF/XML output declares the prefixes it makes up (`<ns3:p>` was written with no `xmlns:ns3`).
- `ParallelBZip2DecompressorStream` rejects concatenated input; it returned the first stream alone.
- `tools/update-submodules.ps1` under Windows PowerShell 5.1.

### Added

- GitHub Actions CI: `dotnet test` on macOS arm64 and x64, Linux x64 and arm64, Windows x64 and arm64.
- ADR-059 phase 1: the RDF format suites load the RDF 1.2 manifests, and the canonical-form tests run (`CanonicalForm`).
- `docs/architecture/technical/compression.md`; ADR-036 Completed; ADR-009 admits TraceEvent and Roslyn.

### Tests

- 30 new tests, and 341 more W3C tests: 1,334 RDF format tests, 1,180 passing, 154 known failures (RDF 1.2 features). Full suite on omega: 6,605 tests, 0 failed, 169 skipped.

## [1.8.36] - 2026-10-29

**Mercury: RDF/XML namespaces by Namespaces in XML.** See [docs/releases/1.8.36.md](docs/releases/1.8.36.md).

### Changed

- A namespace declaration ends with its element (Namespaces in XML §6.1); it was bound for the rest of the document.
- An undeclared prefix is a parse error (it gave the IRI of the local name alone), and so is `xmlns:p=""`; `rdf` must be declared (RDF/XML §2.6, §5.1).
- RDF/XML's attributes are matched by namespace: `r:about` under a prefix bound to the RDF namespace is the subject; `rdf:about` under `rdf` bound elsewhere is a property. The same attribute under two prefixes is an error (§6.3).
- A property element's `rdf:value` (or any non-syntax `rdf:` attribute) makes its object a blank node.

### Fixed

- One namespace scope (`DeclareNamespace`, `EndNamespaceScope`), used by the XML literal canonicalizer too; one attribute reader keyed by namespace; one property-attribute test (`PropertyAttributePredicate`) replacing two drifted copies.

### Tests

- 22 new tests; W3C unchanged (6 known failures, all SPARQL 1.0).

## [1.8.35] - 2026-10-29

**Mercury: an XMLLiteral is its canonical form.** See [docs/releases/1.8.35.md](docs/releases/1.8.35.md).

### Changed

- An RDF/XML `parseType="Literal"` is its exclusive canonical form (xml-exc-c14n with comments, §7.2.17): visibly used namespaces only, the default included, declarations sorted by prefix; attributes sorted by namespace IRI then local name; empty elements as start and end tags; canonical escapes; CDATA as its text; line ends as LF.
- A self-closing `parseType="Literal"` is `""^^rdf:XMLLiteral`; a self-closing `parseType="Collection"` is `rdf:nil` (§7.2.19); any other parseType is treated as Literal (§7.2.20).

### Fixed

- An end tag inside an XML literal was written as `<//b>`.
- `OrderedParallelPipelinePoCTests` could hang the suite: its pipeline copy ended on the channel's `Reader.Completion`, which is set after the last worker can signal. It now ends on a producer-done flag, as `ParallelBZip2DecompressorStream` does.

### Tests

- 13 new tests; 2 W3C known failures removed, 6 remain (all SPARQL 1.0).

## [1.8.34] - 2026-10-29

**Mercury: function arguments by the spec.** See [docs/releases/1.8.34.md](docs/releases/1.8.34.md).

### Changed

- A string function takes a string literal (§17.4.3): an IRI, a number or another datatype is a type error; `STR()` gives an IRI's text. `text:match` still reads IRIs (ADR-051).
- CONTAINS, STRSTARTS and STRENDS check argument compatibility (§17.4.3.9–11).
- REGEX and REPLACE take XPath's flags: `q` makes the pattern (and REPLACE's replacement) literal; an unknown flag is an error (FORX0001).
- YEAR … TZ take an `xsd:dateTime` (§17.4.5); `24:00:00` is the next day's `00:00:00`.

### Fixed

- One string-literal test (`Value.IsStringLiteral`), one regex builder (`RegexOf`), one dateTime reader (`XsdDateTime.TryRead`); the date functions' loose reader is deleted.

### Tests

- 30 new tests; 23 existing tests rewritten to the spec forms; 3 W3C known failures removed, 8 remain.

## [1.8.33] - 2026-10-29

**Mercury: IRIs and constants as their terms.** See [docs/releases/1.8.33.md](docs/releases/1.8.33.md).

### Changed

- An escape of a character IRIREF excludes (`<s\u0020>`) is a syntax error in Turtle, TriG, N-Triples and N-Quads; N-Quads and TriG reject the written characters they accepted.
- A query's relative IRIs are resolved against its BASE when it is parsed (§4.1.1.1), each against the BASE in effect where it is written.
- A constant in a pattern, VALUES, a CONSTRUCT template or Update data is stored and matched as its RDF term: every quote form, a prefixed datatype, a number in a template.
- `:p +5` is `:p` with the object `"+5"^^xsd:integer`, not the path `:p+` (§19.8); `?1` is a variable.

### Fixed

- One IRIREF character class (`RdfIri.IsIriRefCharacter`), one constant-to-term rule (`LiteralForm.StoredTerm`), one path-modifier reader (`PathModAt`), each replacing copies that had drifted.

### Tests

- 47 new tests; 20 W3C known failures removed, 11 remain.

## [1.8.32] - 2026-10-29

**Mercury: grouping and aggregates by §18.2.4 and §18.5.** See [docs/releases/1.8.32.md](docs/releases/1.8.32.md).

### Changed

- A grouped query's trailing VALUES is joined with its groups after HAVING, before the SELECT expressions (§18.2.4.3): it can be projected and used, and no longer multiplies an aggregate's input.
- ORDER BY sorts after the SELECT expressions (§18.2.5), so it orders by an aggregate's or expression's variable, with or without LIMIT.
- HAVING and ORDER BY compute their own aggregates for each group (§18.2.4.1); an aggregate in either makes the query group (§11.4).
- COUNT counts bound, non-error values (§18.5.1.2).
- SUM and AVG have the type of their arithmetic (§18.5.1.3–4): SUM of integers is an integer, AVG of integers a canonical decimal (`"2.0"`), a string is an error.
- `(expr AS ?v)` is a syntax error when `?v` is in scope in the WHERE, GROUP BY or the trailing VALUES (§18.2.4.4); a malformed aggregate (`SUM(?x, ?y)`, `COUNT()`, a stray SEPARATOR) is a syntax error.

### Fixed

- An aggregate's argument is any expression (`COUNT(?o + 1)`), and a SELECT expression may begin with one (`(MAX(?o) - MIN(?o) AS ?span)`).
- DISTINCT over grouped rows merges equal rows when an expression uses an aggregate.

### Tests

- 78 new tests; 5 W3C known failures removed, 31 remain.

## [1.8.31] - 2026-10-29

**Mercury: syntax by the grammar, FROM as one merged graph, property paths by §18.6.** See [docs/releases/1.8.31.md](docs/releases/1.8.31.md).

### Changed

- Invalid syntax is an error: a missing, leading or doubled `.`; a blank node or literal as a predicate or GRAPH name; a blank-node label in two basic graph patterns (§19.6); `[,]`, `[;]` and `[]` alone as a triple.
- FROM NAMED with no FROM gives an empty default graph (§13.2), and USING NAMED with no USING likewise. FROM and FROM NAMED lists are sets.
- A FROM dataset's default graph is the RDF merge of the FROM graphs: a triple in two of them matches once, and property paths walk across them.
- An alternative path keeps the Union's duplicates whichever end is bound (§18.6).
- ORDER BY (and MIN/MAX) order IRIs by their text, without the angle brackets.

### Fixed

- Every property path works inside `[ ... ]`; two sequences in one pattern no longer share a middle node.
- With both ends unbound, `(x/y)|p` no longer fails, `p?`, `(P)?` and `^p?` include the zero-length matches, and `^(P)` binds both ends; a bound object end of `(P)?` is walked backward.
- Prefixed names follow [140] and [169] (Unicode names, dots, empty local names, `\-` escapes); an escaped quote in a long string; digit subtags in language tags; FILTER with an empty-prefix function.
- The scan's stack frames shrink (Initialize 5,920 → 2,000 bytes, MoveNext 5,168 → 1,392); every probed query shape completes in 23 KB.

### Tests

- W3C suites pinned at upstream main (rdf-tests `d01b141`); the 26 new failures triaged. 36 known failures remain, each with its cause.

## [1.8.30] - 2026-10-28

**Mercury: MIN and MAX order as ORDER BY does.** See [docs/releases/1.8.30.md](docs/releases/1.8.30.md).

### Fixed

- MIN and MAX read numbers only: over dates, strings or IRIs they returned nothing. They now order values as ORDER BY does (§18.5.1.4–5) and return the winning term as stored.

## [1.8.29] - 2026-10-28

**Mercury: the SPARQL 1.0 suite runs, and an expression value is the RDF term** ([ADR-056](docs/adrs/mercury/ADR-056-expression-value-is-the-term.md)). See [docs/releases/1.8.29.md](docs/releases/1.8.29.md).

### Changed

- BIND and SELECT expressions return terms: `BIND(1 + 1 AS ?x)` gives `"2"^^xsd:integer`, `BIND("a" AS ?x)` gives `"a"`.
- Strings are not coerced to numbers (`"30" = 30` is false, `"5" + 1` an error); an undeclared datatype prefix, `xsd:` included, is an error; `7 / 2` is an `xsd:decimal`.

### Fixed

- The evaluator kept only a number for a numeric term (`"01"^^xsd:short` became 1), and comparisons had no error outcome, so `!=` and `!` kept rows with no answer.
- Each loaded document's blank nodes are its own; a template's blank nodes are new per solution; a blank node is its own kind of term in an expression.
- Collections, property lists and sequence paths kept 32 triples; the binding table 64 bindings; CONSTRUCT templates 16.
- A bracket inside a string broke FILTER, BIND, SELECT expressions, aggregates and HAVING; ORDER BY takes expressions and more than 4 conditions.
- One template grammar for INSERT/DELETE DATA, Update templates and CONSTRUCT; a keyword is a whole word.
- Nested OPTIONAL follows LeftJoin; a node subject is expanded once.
- The SPARQL 1.0 W3C manifests run: 427 of 483.

## [1.8.28] - 2026-10-28

**Mercury: DESCRIBE reads every graph.** See [docs/releases/1.8.28.md](docs/releases/1.8.28.md).

### Fixed

- **DESCRIBE read only the default graph**; it now reads the default and every named graph, each triple once, or only the FROM / FROM NAMED graphs.
- **DESCRIBE ignored AS OF, DURING and ALL VERSIONS.**
- The DESCRIBE target list ended at a prefixed name starting like a keyword (`orders:x`), and read `AS OF` as a target.

## [1.8.27] - 2026-10-28

**Mercury: DESCRIBE, SELECT *, $x and blank nodes follow the spec** ([ADR-055](docs/adrs/mercury/ADR-055-query-where-one-parse.md) D1, D3, D7). See [docs/releases/1.8.27.md](docs/releases/1.8.27.md).

### Fixed

- **DESCRIBE described nothing**; it now describes its IRI, variable and `*` targets.
- **`$x` and `?x` were two variables**, and most clauses did not read `$x` at all.
- **`SELECT *` listed only variables some row bound**; it now lists the WHERE's in-scope variables.
- **A blank node in a pattern (`?s ?p _:x`) matched nothing**; it now acts as a variable and joins.
- `SELECT DISTINCT *` kept rows that differed only in a pattern's blank node; `DESCRIBE *` described that blank node.
- **CONSTRUCT ignored ORDER BY with LIMIT, and OFFSET**; a template's `_:b` was one node across all solutions.
- CONSTRUCT and DESCRIBE failed on a triple over 2,048 characters.
- The BIND scope check missed VALUES and SERVICE variables; a sub-`SELECT *` dropped its trailing VALUES variable.

## [1.8.26] - 2026-10-28

**Mercury: a query's WHERE is parsed once** ([ADR-055](docs/adrs/mercury/ADR-055-query-where-one-parse.md)). See [docs/releases/1.8.26.md](docs/releases/1.8.26.md).

### Fixed

- **VALUES kept at most 4 variables and 16 values** and dropped the rest without an error; it now has no size limit.
- **Valid queries failed to parse:** a top-level 3-way UNION, and GRAPH in a nested group or a UNION branch.
- **A VALUES after ASK, CONSTRUCT or DESCRIBE was ignored**, and so was any text after the end of a query.
- An empty trailing VALUES was ignored; `1e3`, `'single'` and `"""long"""` were errors in VALUES; malformed VALUES could be accepted; `VALUES $x` did not join `?x`.
- **Sub-SELECT:** a `{` in its projection was run as its WHERE; `SELECT *` lost variables after a `}` in a string; one HAVING condition only; GROUP BY rules unchecked.
- BIND could rebind a variable an earlier sub-SELECT projects.
- **EXPLAIN drew a different plan from the one that ran**; it now draws the pattern tree.
- CONSTRUCT WHERE accepted a property path; ASK rejected a solution modifier.

### Changed

- The flat WHERE parser and its readers are deleted (about 7,600 lines net). A simple SELECT needs 23 KB of stack instead of 182 KB.
- On Linux, use Microsoft's .NET build ([runbook](docs/operations/runbook-linux-dotnet-runtime.md)).

## [1.8.25] - 2026-10-27

**Mercury: no silent drops, LIMIT 0, one route for every WHERE.** See [docs/releases/1.8.25.md](docs/releases/1.8.25.md).

### Fixed

- **Update templates dropped triples silently** past 8 per GRAPH block, 4 GRAPH blocks or 32 default-graph triples; object lists (`,`) were a syntax error.
- **A sub-SELECT dropped projected variables and expressions past 8**: it now uses the query's SELECT clause parser.
- **`LIMIT 0` returned every row**; `OFFSET n LIMIT m` ignored the LIMIT.
- **DISTINCT with GROUP BY ran before grouping** (wrong COUNT) and never after it (duplicate rows).
- **A WHERE without triple patterns had its own evaluator**: UNION branches merged, BINDs past 8 and FILTERs past 16 dropped, `ASK {}` false, CONSTRUCT empty.
- **`COUNT(*)` over no solutions returned no row**; a CONSTRUCT without top-level triples ran its template as the WHERE.

### Changed

- One `LimitOffsetClause` from parser to results; LIMIT/OFFSET without an integer is a syntax error. The parser records the WHERE group's start. About 600 lines of copied or dead code removed.

## [1.8.24] - 2026-10-27

**Mercury: every result row keeps its own column names.** See [docs/releases/1.8.24.md](docs/releases/1.8.24.md).

### Fixed

- **OPTIONAL values vanished and UNION rows got the wrong names**: `SparqlEngine.Query` named columns from the first row and read later rows by position; each row is now named by its own bindings.
- **`SELECT *` listed only the first row's variables**: it lists every variable a row binds, in source order.
- **`$x` variables came back as `var0`.**

### Added

- [ADR-055](docs/adrs/mercury/ADR-055-query-where-one-parse.md) (Proposed): parse a query's WHERE once.

## [1.8.23] - 2026-10-27

**Mercury: DELETE ends a fact's valid time** ([ADR-054](docs/adrs/mercury/ADR-054-delete-ends-valid-time.md)). See [docs/releases/1.8.23.md](docs/releases/1.8.23.md).

### Fixed

- **A delete erased the fact from every AS OF view**: `DeleteCurrent` (all SPARQL deletes) now ends the version at the delete's time.
- **A re-insert after a delete was silently dropped**: it now creates a new version.
- **DELETE flagged the earliest version, not the current one**; counts reported deletes of already-deleted triples.
- **`DELETE { x } INSERT { x }` split history**: such a quad now leaves both sets.
- **Pruning `PreserveAll` brought retracted facts back**; WAL recovery skipped unknown operations (now throws).

### Changed

- WAL: operation 2 renamed `Retract`; new `End = 5`, idempotent on replay. `QuadStore.Delete`/`DeleteBatched` renamed `Retract`/`RetractBatched` (exact interval). `ResolvedTemporalQuad.RetractedAt`.

### Added

- `mercury --repair-deletes [--dry-run] [--restore <graph>@<time>]`.

## [1.8.22] - 2026-10-27

**Mercury: one pattern path for SPARQL UPDATE** ([ADR-052](docs/adrs/mercury/ADR-052-update-where-one-pattern-path.md), Completed). See [docs/releases/1.8.22.md](docs/releases/1.8.22.md).

### Fixed

- **Update WHERE silently wrote nothing or deleted too much**: it is now parsed by the pattern-tree grammar and evaluated by `TreeJoinExecutor`, like a query's WHERE; one function instantiates every template.
- **`OPTIONAL { GRAPH … }` and other group forms were rejected in an Update WHERE**: they now parse.
- **BIND results were stored unquoted**: `LiteralForm.TermForBinding` turns a binding into a stored term.
- **Queries dropped the rest of a group after a comma object list** (`?s :p ?a, ?b . …`): [79] ObjectList is handled; an unclosed group is now an error.
- **One dataset-setup copy didn't expand prefixed graph names**: Query and Update share `QueryExecutor.ResolveDataset`.
- **`--version` reported 1.8.16**: assembly, file and informational versions now derive from `<Version>`.

### Changed

- `DELETE WHERE { … FILTER … }` is a syntax error, as the spec requires.
- text:match trigram pre-filtering applies to Update WHEREs.

## [1.8.21] - 2026-10-27

**DrHook: an attach waits for the target's runtime debugger** ([finding 99](poc/drhook-engine/findings/99-attach-before-debugger-started-segv.md)). See [docs/releases/1.8.21.md](docs/releases/1.8.21.md).

### Fixed

- **An attach during the target's runtime startup could SIGSEGV the debugger host (Linux, macOS)**: `Attach` / `AttachAndOwn` now wait up to 10 s for the target's `.NET Debugger` thread, else refuse with `CORDBG_E_TIMEOUT`.
- **`ConcurrentPauseStopTest` synced on the clock**: it now runs to a breakpoint inside the exception flood before it pauses.
- **`WindowsSpawnTests` asserted a scheduler state**: it now checks that a suspended child does not run before it is resumed.

## [1.8.20] - 2026-10-27

**DrHook: a Windows debuggee's console is isolated; a Linux host crash fixed** (findings [97](poc/drhook-engine/findings/97-windows-launch-stdio-isolation.md), [98](poc/drhook-engine/findings/98-dbgshim-unload-tls-destructor-segv.md)). See [docs/releases/1.8.20.md](docs/releases/1.8.20.md).

### Fixed

- **A launched Windows debuggee shared the host's stdin, stdout and stderr**: the Windows launch now owns its spawn (`WindowsSpawn`), with NUL stdin and DrHook-owned pipes.
- **Launch with environment overrides threw on Windows**; it works now.
- **The test host could SIGSEGV on Linux** after a session freed libdbgshim; the library now stays loaded for the process's lifetime.

## [1.8.19] - 2026-10-26

**DrHook on Windows arm64: the full suite passes** ([finding 96](poc/drhook-engine/findings/96-windows-arm64-first-run.md)). See [docs/releases/1.8.19.md](docs/releases/1.8.19.md).

### Fixed

- **DrHook integration targets could not start on Windows**: `TargetSpawn` ran them under `/bin/bash`. On Windows the target is a direct child and a Job Object replaces the process group.

### Added

- **`SpawnedProcessJob`** (Windows test harness): the test host joins a `KILL_ON_JOB_CLOSE` job, so every descendant is a member from creation; `KillAllButHost` ends a run. `SpawnedProcessJobTest` checks an orphaned grandchild is killed with it.

## [1.8.18] - 2026-10-26

**Mercury on Windows: presized files are sparse; first Windows arm64 run.** See [docs/releases/1.8.18.md](docs/releases/1.8.18.md).

### Added

- **`SparseFile.SetLength(FileStream, long)`** in `Mercury.Runtime`: marks the file sparse on Windows before setting its length.

### Fixed

- **Presized storage files reserved their full length on Windows** (NTFS is not sparse unless asked), so bulk-mode stores failed at creation with "not enough space on the disk" and default stores took about 5.6 GB each. `BTreeFile`, `HashAtomStore` and `TrigramIndex` now size and grow their files through `SparseFile.SetLength`.
- **`TextMatch_TrigramPreFiltering_ReducesEvaluations` never deleted its store.**

### Changed

- DrHook tests that silently returned on Windows now report as skipped, with their reason.

## [1.8.17] - 2026-10-26

**Mercury's store pool reports its state; first Linux arm64 run.** See [docs/releases/1.8.17.md](docs/releases/1.8.17.md).

### Added

- **Store pool events** on `IObservabilityListener`: `OnStorePoolCapacity` (capacity decision at creation and what bounded it), `OnStorePoolRentBlocked` / `OnStorePoolRentResumed`. Written to JSONL as `store_pool_*` records.
- **`DiskSpaceGuard.FileSystemOf(path)`**: the filesystem that holds a path.

### Fixed

- **Mercury.Tests hung on a Linux VM with a small tmpfs `/tmp`.** Free space was measured on `/` (`Path.GetPathRoot`), so the pool allowed 2 stores where a test needed 3, and `Rent()` waited forever. Free space is now measured on the path's filesystem, in one function shared by the pool, `QuadStore`, the disk-free metric and the CLI.
- **The pool's store-size estimate ignored `ForceAtomHashCapacity`**, over-estimating `--atom-hash` bulk-load pools by 8 GB.
- **DrHook flood tests disposed on the clock**; on Linux arm64 the target exited first. They now dispose on the target's first thread callback in its work loop ([finding 95](poc/drhook-engine/findings/95-flood-test-target-exits-before-dispose.md)).

### Changed

- Pool tests follow the pool's events instead of sleeping, use test-sized stores, and check capacity first. xunit diagnostic messages are enabled for Mercury.Tests.

## [1.8.16] - 2026-10-26

**DrHook: VSTest tests sync on the target, not the clock** ([finding 94](poc/drhook-engine/findings/94-vstest-dispose-during-handshake.md)). See [docs/releases/1.8.16.md](docs/releases/1.8.16.md).

### Fixed

- **Two VSTest integration tests failed every run on elite.** They slept 500 ms, then ended the session; the SIGTERM landed during the testhost's handshake with vstest.console, which then waited out its 90 s timeout. Both now run to a breakpoint in the target's `[Fact]` first; `BriefWork_NaturalExit` then waits for a real natural exit and checks exit code 0.

## [1.8.15] - 2026-10-26

**Tests run on Microsoft.Testing.Platform.** See [docs/releases/1.8.15.md](docs/releases/1.8.15.md).

### Fixed

- **`dotnet test` on the whole solution failed on the .NET 10 SDK** ("Testing with VSTest target is no longer supported by Microsoft.Testing.Platform"): the solution mixed VSTest and MTP projects. Every test project now runs on MTP.

### Changed

- `global.json` selects Microsoft.Testing.Platform as the `dotnet test` runner.
- The 7 xunit projects moved from xunit v2 to `xunit.v3` 4.0.2; run-time skips use `Assert.SkipWhen`/`Assert.SkipUnless`, and tests pass `TestContext.Current.CancellationToken`.
- `MSTest.Sdk` 4.2.3 → 4.5.1; the stale `TestingPlatformDotnetTestSupport` property is removed.
- The legacy VSTest DrHook target is out of the solution, with its own `global.json`; `TargetSpawn.Vstest` runs from its folder and uses the test's own build configuration instead of `-c Release`.

## [1.8.14] - 2026-10-25

**DrHook: a rebuilt target stays visible** ([finding 93](poc/drhook-engine/findings/93-deleted-executable-process-listing.md)). See [docs/releases/1.8.14.md](docs/releases/1.8.14.md).

### Fixed

- **A process with a deleted executable broke the process listing on Linux.** `ProcessInspector.ListDotnetProcesses` threw `FileNotFoundException` on its `<path> (deleted)` main module, and `drhook_processes` silently dropped it, hiding leftover targets running an old build. Both now keep the process and mark it.

### Changed

- `drhook_processes` rows have an `"executableDeleted"` field; `DotnetProcess` has an optional `ExecutableDeleted` parameter.
- `drhook_processes` uses the engine's listing instead of its own copy, so it also gets the 2-second discovery bound.
- DRHOOK.md's test table lists every test project with its current count.

## [1.8.13] - 2026-10-25

**DrHook runs on Linux** ([finding 92](poc/drhook-engine/findings/92-linux-first-run.md)). See [docs/releases/1.8.13.md](docs/releases/1.8.13.md).

### Fixed

- **`libdbgshim` was not found on a distro-built .NET**, which reports a distro RID (`ubuntu.26.04-x64`). The lookup and package selection now fall back to the portable RID.
- **Launching a target corrupted memory on glibc.** The spawn code assumed macOS types, flags and signal numbers. Each platform now declares its own exactly.
- **VSTest test runs leaked their process trees** because dash refuses `set -m` without a terminal. Targets are spawned under bash.
- **A test abandoned at its timeout left its targets running.** Every spawn is recorded in its own process group and killed at assembly cleanup (`c0c76c6`, test harness only).

### Changed

- Launch on musl is refused until its types are measured. Attach is unaffected.
- Each integration test has a 120 s limit.

## [1.8.12] - 2026-10-25

**Mercury: every operation of a `;`-chained SPARQL update runs** ([ADR-046](docs/adrs/mercury/ADR-046-multi-operation-update-facade.md), Completed). See [docs/releases/1.8.12.md](docs/releases/1.8.12.md).

### Fixed

- **Chained updates ran only their first operation.** `SparqlEngine.Update` parsed one operation and silently dropped the rest, on every surface (MCP, HTTP, CLI, REPL). It now runs the tested sequence path (`ParseUpdateSequence` + `ExecuteSequence`). The whole request parses before anything runs.
- **A missing `;` between operations dropped the second one.** It is now a parse error.
- **`LOAD SILENT` failed on reported errors** (file not found, size or triple limits). SILENT now suppresses those as well as thrown ones.

### Changed

- A failing operation stops the operations after it and names itself in the error (`Update operation 2 of 3 failed; …`). Earlier operations keep their effects.
- The bootstrap docs load into `<urn:sky-omega:bootstrap>` instead of the default graph, where recall could not see it. The repair for an existing store is `MOVE DEFAULT TO <urn:sky-omega:bootstrap>`.

## [1.8.11] - 2026-10-24

**DrHook: the braid, cooperation-free visual capture, and the production pass.** See [docs/releases/1.8.11.md](docs/releases/1.8.11.md).

### Added

- The hypothesis as a debug-state delta in the live view, and `DrHook.Capture`, which saves the braid to a Graph-profile Mercury store (ADR-012 Phase 3).
- `drhook_snapshot_image`: the current debug state as a PNG, BCL-only.
- `drhook_capture_visual`: a GUI app's own window pixels, captured by func-eval with no change to the app (ADR-012 Q8 a). Attach falls back to Pause for idle GUI apps.
- `drhook-viz-tui`: the full-screen TUI dashboard (ADR-012 Phase 4; Q2 and Q5 resolved).
- A post-capture UI-liveness check (`uiLiveness` on detach, `AnomalyKind.UiThreadUnresponsive`).
- Span-aware expression evaluation: `Span<T>.Length` in conditions and logpoints (ADR-013, Completed).
- ADR-015 run-until-anomaly (Proposed).

### Fixed

- Findings 87–91: a dual-reaper FailFast; dbgshim `EnumerateCLRs` crashing the debugger on Metal GUI apps; an idle Borrowed detach leaking and crashing the host; VSTest test hosts waiting for a debugger leaking (346 of them, 17 GB); a `VSTEST_HOST_DEBUG` attach race.
- Breakpoints with no policy, and exception filters, never counted their hits.
- A breakpoint set at launch or attach could not be removed by id.
- Mercury: `GetNamedGraphs` failed on Graph-profile stores.

### Changed

- Docs and help texts give the store path for macOS, Linux and Windows.

## [1.8.9] - 2026-06-26

**DrHook debug-state visualization — a surface-agnostic model published over a Unix-domain socket to human-launched views** ([ADR-012](docs/adrs/drhook/ADR-012-debug-state-surfaces.md) Phases 1–2). See [docs/releases/1.8.9.md](docs/releases/1.8.9.md).

### Added

- **The debug-state model + transport** (ADR-012 Phase 1–2). The engine assembles a self-contained `DebugStateSnapshot` (+ a `DebugStateDelta` stream atop `IDebugEventSink`), and `DrHook.Engine/Transport/DebugStateServer` publishes snapshot-on-connect + the delta stream over a fixed Unix-domain **rendezvous socket** (`~/Library/SkyOmega/drhook/session.sock`). `EngineSteppingSession` wires it as a 4th `CompositeEventSink` member and publishes a snapshot after each stop — the request-thread driver owns capture, so the transport never calls into `DebugSession` (no transport↔stepping race); best-effort (a transport fault never breaks a debug response). `DebugStateServer` is restartable for the per-session start/stop lifecycle.
- **A layered visualization client**, mirroring `Mercury.Abstractions ← Mercury.Sparql.Tool ← Mercury.Cli.Sparql`: **`DrHook.Wire`** (zero-dependency NDJSON protocol contract — `Wire*` DTOs + source-gen `WireCodec` + `WireRendezvous`), **`DrHook.Viz`** (BCL-only client library — `DebugStateClient` + `DebugStateClientModel` + `IDebugStateView`, references only `DrHook.Wire`), **`DrHook.Viz.Console`** (`drhook-viz-console`, the first console view and the first proper DrHook debuggee).
- **Tests:** 4 `DrHook.Wire.Tests` (codec round-trip) + 6 `DrHook.Viz.Tests` (the client end-to-end against a live server + console rendering); `DrHook.Engine.Tests` **135 → 154** (the snapshot model + the transport server, incl. a restart test). Dogfooded end-to-end through the real DrHook MCP.

### Resolved (ADR-012 open questions)

- **Q1 topology** — MCP-server-as-host (no broker); views are connect-in clients.
- **Q4 wire format** — newline-delimited JSON via `System.Text.Json`, through a thin wire-DTO layer.
- **Q6 dashboard lifecycle** — attach-only; views are ephemeral, the session is LLM-owned.
- **Q7 rendezvous** — a fixed well-known Unix-domain-socket path, one active session at a time.
- **Q3 (lifecycle half)** — terminating a view never affects the ongoing session.

Phases 3–6 (the `(hypothesis, observation)` braid, the full TUI, command-in control, the Avalonia GUI) and Q2/Q5 + the command half of Q3 remain open.

## [1.8.5] - 2026-06-22

**DrHook navigable inspection + the Mercury silent-drop fix it surfaced** (a dogfooding release). See [docs/releases/1.8.5.md](docs/releases/1.8.5.md).

### Fixed

- **Mercury: silent result-binding drop** ([ADR-050](docs/adrs/mercury/ADR-050-growable-result-binding-buffer.md)). `BindingTable.Bind` silently returned on string-buffer overflow, so any string literal whose lexical form exceeded the fixed 1 KB result buffer (i.e. ≥ 1023 chars) vanished from SELECT result rows (the row came back without the binding) — a read-back bug that also corrupted long `ck`/memory writes. The buffer now GROWS on demand via `ArrayPool<char>.Shared` (steady state stays zero-GC; growth is pooled), bounded by the store's `MaxAtomSize` (the literal-size policy, now specified — RDF/SPARQL are unbounded and no surveyed provider publishes a small cap). Verified: `tools/repro-literal.cs`, `LongLiteralRoundTripTests` (500–100,000 chars), full suite 4,699/0/6, and live under DrHook.

### Changed

- **DrHook: lazy, navigable variable inspection** ([ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) inspection item + [ADR-013](docs/adrs/drhook/ADR-013-value-type-refstruct-inspection.md) D1/D2). The eager depth walk crashed the engine (native `SIGSEGV` in coreclr's unwinder) over a wide live object graph. `drhook_locals` now returns ONE level with a `hasChildren` flag; the new `drhook_expand` tool navigates deeper on demand, one bounded level at a time — full observability without the eager walk. Extended to VALUETYPE structs/spans and BYREF ref-struct receivers. 119/119 DrHook engine tests.

### Added

- `drhook_expand` MCP tool — lazy, navigable, one-level-per-call expansion of an object / array / struct / span at a stop.
- `MaxAtomSize`-bounded growable result-binding buffer; `LongLiteralRoundTripTests`.
- ADRs: Mercury [ADR-050](docs/adrs/mercury/ADR-050-growable-result-binding-buffer.md) (Completed), DrHook [ADR-013](docs/adrs/drhook/ADR-013-value-type-refstruct-inspection.md) (Accepted, D1/D2), [ADR-014](docs/adrs/drhook/ADR-014-inspection-fault-containment.md) (Proposed — inspection-fault containment + value-type read safety, the next gap the dogfood surfaced).

## [1.8.4] - 2026-06-21

**Mercury convergence: one execution path, one expression evaluator.** See [docs/releases/1.8.4.md](docs/releases/1.8.4.md).

### Changed

- **One SPARQL `[110]` expression evaluator** ([ADR-049](docs/adrs/mercury/ADR-049-unified-expression-evaluator.md), divergence S2 closed). FILTER and BIND now both evaluate `FilterEvaluator.EvaluateToValue` — FILTER derives its boolean via `CoerceToBool(...)`, BIND binds the produced term and leaves the variable unbound on error, exactly as SPARQL §17/§18 frame it. FILTER gains arithmetic and the full value grammar; BIND gains `||` / `&&` / `!` and the boolean predicates. The 9 BIND / SELECT-expression / GROUP-BY-expression call sites and the 3 per-row `IncrementBnodeRowSeed` calls were routed accordingly; FILTER switched to `CoerceToBool(ValueOr())`.
- **`TreeJoinExecutor` is the sole SPARQL execution path** ([ADR-047](docs/adrs/mercury/ADR-047-default-path-cutover.md)) — first released here (landed on `main` after 1.8.3). All four default-path carve-outs (VALUES+triple, sub-query, FROM, SERVICE) route through the tree.
- **Cross-format canonicalizers converged** onto shared `RdfEscape` / `RdfIri` / `RdfNumeric` in `Mercury/Rdf` (divergence S1, commits `afd73f8`→`8152f17`) — JSON-LD, Turtle, TriG, RDF/XML, N-Triples, and N-Quads delegate escape decoding, relative-IRI resolution, and numeric/boolean xsd typing instead of each carrying its own.

### Added

- `FilterEvaluator.EvaluateToValue` — the single `[110] Expression → Value` evaluator (logical connectives, comparisons, `IN`, arithmetic, every built-in), with base-IRI resolution for `IRI()`/`URI()` and `@lang` / non-numeric-datatype preservation in literal parsing.
- Two demonstrated-gap conformance locks: `Filter_WithArithmetic_Evaluates` and `Bind_WithLogicalOr_Evaluates`, plus the frozen `Adr049FunctionReconciliationProbeTests` pinning the exact lexical output of every shared built-in.

### Removed

- **`BindExpressionEvaluator` (2,336 lines)** and the old FILTER boolean-grammar duplication (~165 lines). (ADR-047 also removed the ~14 K-line slot-operator execution engine.)

### Fixed

- **Date/time accessors extract components from the lexical form** (`YEAR`…`SECONDS`, `TZ`, `TIMEZONE`). The old `DateTime.TryParse` path converted a timezone offset to machine-local time, giving a wrong, non-deterministic component (e.g. `HOURS` of `…15:38:02-08:00`).
- **`STRDT` / `STRLANG` / `DATATYPE` conformance** — `STRDT` no longer double-brackets the datatype IRI and rejects a language-tagged first argument (RDF 1.1 `xsd:string`-is-simple handled); `STRLANG` rejects a language-tagged first argument; `DATATYPE` recovers the datatype from the preserved lexical form so `decimal` / `double` / `integer` stay distinct. `LANG` of a plain literal returns `""` (not unbound).
- **Latent FILTER hang** on a compound function argument (`COALESCE(1 + 1, 0)` — the argument parser parked on the operator and spun forever); and `IRI(x)` now compares equal to the literal `<x>`.

## [1.8.3] - 2026-06-06

### Changed

- **DrHook MCP tool surface renamed to established IDE-debugger convention** ([ADR-010](docs/adrs/drhook/ADR-010-mcp-tool-surface-redesign.md) Tier 1). Tools now follow VS / VS Code / Rider vocabulary and agree with the substrate's own `DebugSession.Launch` / `.Attach` verbs: `drhook_launch` (was `drhook_step_run` — launches a NEW process), `drhook_attach` (was `drhook_step_launch` — attaches to a running PID), `drhook_stop` (was `drhook_step_stop`; the normal session end), `drhook_continue` / `drhook_pause` (was `drhook_step_continue` / `drhook_step_pause`), `drhook_step_over` (was `drhook_step_next`), the `drhook_break_*` family — source / function / exception / list / remove / clear (was `drhook_step_breakpoint*` / `drhook_step_break_*`), and `drhook_locals` (was `drhook_step_vars`). `drhook_step_into` / `drhook_step_out` keep their names. The inverted internal adapter methods (`EngineSteppingSession.RunAsync` launched while `LaunchAsync` attached) are corrected to match. Stale `netcoredbg` / DAP references in descriptions removed. 20 tools (incl. the D1 lifecycle additions below).

### Removed

- **`drhook_step_test`** MCP tool — it only ever returned a structured "not implemented" error. Project-aware launch from a `.csproj` (dispatching MTP / VSTest internally) is the planned replacement (ADR-010 Tier 3); until then, attach to the testhost child with `drhook_attach`.

### Added

- **`drhook_detach`** (detach, leave the target running) and **`drhook_kill`** (forced termination — anomaly path) MCP tools ([ADR-011](docs/adrs/drhook/ADR-011-lifecycle-console-dashboard.md) D1), completing the `stop` / `detach` / `kill` lifecycle triad. The triad is now complete for both ownership models: `drhook_detach` leaves an Owned (launched) target running via `DetachLeaveRunning` with disown-and-reap (F-010-2, closed in 1.8.3) and detaches from Borrowed (attached) targets — refusing outstanding breakpoints (deactivate first). `drhook_kill` force-terminates Owned targets via `DebugSession.Abandon` (SIGTERM brief-grace → SIGKILL) and Borrowed (attached) targets (F-010-1, closed in 1.8.3). (`kill`, not `terminate`: "terminate" is the genus and collides with DAP's *graceful* terminate, while `stop` already owns graceful-for-Owned.) All three lifecycle tools require a `hypothesis` per Decision principle 5 — echoed in the response (for `kill`, the reason force was needed).
- **`drhook_drain_console`** and **`drhook_drain_log`** MCP tools ([ADR-011](docs/adrs/drhook/ADR-011-lifecycle-console-dashboard.md) D3) surface a launched debuggee's captured stdout/stderr and logpoint output to the agent — via a new surface-agnostic `IDebugEventSink.OnConsoleOutput` event and a `CompositeEventSink` fanning the anomaly / log / console channels to bounded buffers (the surface-agnostic seam ADR-012's future views consume — D5). Console / log / anomaly buffers reset at session start, so the `drhook_drain_*` tools reflect only the current session. **22 tools.**
- **`drhook_launch` honors a launch-time environment override** — closes the silent MCP→substrate drop where environment passed at the MCP layer never reached the spawned target (Owned-only, POSIX; probe 63 / finding 81).
- **Full pending-breakpoints + entry-module hold-gate** — breakpoints bind in lazily-loaded modules, and `drhook_launch` stops at a source breakpoint without requiring a `Debugger.Break` in the target.

### Fixed

- **A launched debuggee's console output no longer corrupts the MCP JSON-RPC channel** ([ADR-011](docs/adrs/drhook/ADR-011-lifecycle-console-dashboard.md) D2, macOS). `drhook_launch` now owns process creation — `posix_spawn` the target SUSPENDED with stdout/stderr redirected to DrHook-owned pipes, then `RegisterForRuntimeStartup` + `SIGCONT` (validated by probe 59 / finding 75) — instead of dbgshim's `CreateProcessForLaunch`, which left the child inheriting the server's stdio fds.
- **Detaching an already-terminated target no longer emits a spurious anomaly** — `DebugSession.Detach` treats `CORDBG_E_PROCESS_TERMINATED` as the expected gone-target outcome (the detach goal is already met), not an `UnexpectedHResult`. Surfaced by the D1 `drhook_kill` live smoke (force-killing a stopped Owned target reliably hit it on the dead-target Dispose→Detach path).
- **Logpoint output is no longer dropped at the MCP layer** ([ADR-011](docs/adrs/drhook/ADR-011-lifecycle-console-dashboard.md) D3). `BoundedLogSink` shipped in Increment 7 but was never wired into the MCP sink (only `BoundedAnomalySink` was, whose `OnLog` is a no-op); the layer now composes it (drained by `drhook_drain_log`), so `suspend='none'` logpoint output reaches the agent. Surfaced while building D3.
- **Source breakpoints now bind when the source file name differs from the assembly name** ([ADR-011](docs/adrs/drhook/ADR-011-lifecycle-console-dashboard.md) D3 follow-up). `drhook_launch` / `drhook_attach` / `drhook_break_source` resolved the module by guessing it from the source-file stem (`Program.cs` → "Program"), so a breakpoint in a normal project (`Program.cs` compiled into `Launch.dll`) failed with "Could not set breakpoint." Resolution now walks the loaded modules and binds on the one whose Portable PDB actually references the file — a new `DebugSession.SetBreakpointAtLine(fileHint, line, policy)` overload; the stem heuristic is removed. Surfaced by the D3 live drain_log smoke; validated by probe 60 + the re-run (finding 76).
- **`drhook_continue` no longer NREs when the debuggee exits during the continue** ([ADR-011](docs/adrs/drhook/ADR-011-lifecycle-console-dashboard.md) D3 follow-up). A `suspend='none'` logpoint that runs to program end makes `WaitForStop` return `ProcessExited`; the response builder then walked a stale stop-thread (`CallbackPump` left `_stopThread` set on `ExitProcess`) → NRE. The pump now clears `_stopThread` on exit (so `GetStackFrames` returns empty for every stop-handler via `WalkManagedFrames`' existing `pThread == 0` guard), and `ContinueAsync` reports a clean `processExited` + cleans up the session — the drain buffers survive, so final logpoint/console output is still drainable — instead of a frame dump. Validated by probe 61 + the live re-run (finding 77).
- **`drhook_locals` no longer mis-serializes boxed values** — typed `JsonValue` dispatch for boxed `RawValue`, so `int` / `bool` / `double` / `string` render with their real types instead of via the object fallback.
- **Mercury: aggregation no longer dropped on the top-level GRAPH execution path** (`b1c5c18`). Solution modifiers are threaded through `FromMaterializedWithGraphContext` + the `QueryExecutor` call site, and the shared materialized-with-graph-context constructor sets `_isMaterialized` so the grouped-collection path scans materialized rows rather than an uninitialized scan. The shared constructor also closes the same latent subquery-aggregate case. Conformance-blind (the W3C suite exercises default-graph aggregation only); surfaced within minutes dogfooding semantic-memory recall, where all data lives in named graphs. +4 `QueryExecutorTests.GraphAggregation` tests (RED before, GREEN after); 421/421 SPARQL 1.1 Query conformance held.

## [1.8.2] - 2026-05-23

**Headline:** DrHook substrate-independence reached. `src/DrHook/` retired entirely; `DrHook.Engine` is the sole .NET runtime-observation substrate. Phase 3 substrate arc complete.

### What 1.8.2 carries

- **Object-inspection substrate complete:** reference-string rendering via `ICorDebugStringValue.Dereference` (probe 35); subclass walk in member resolution (probe 36 within-module, probe 37 cross-module via `ICorDebugType.GetBase`); subclass-aware exception filter (probe 38); object field walking depth ≥ 2 (probe 39); array rendering for SZARRAY depth ≥ 2 (probe 40 — Phase 3 substrate COMPLETE).
- **`libdbgshim` bundled per-RID** via `Microsoft.Diagnostics.DbgShim.<rid>` `<PackageReference>`. `DbgShim.cs` resolver primary lookup at `AppContext.BaseDirectory/runtimes/<rid>/native/`; `DBGSHIM_PATH` retained as the explicit-override knob. See finding 50.
- **Structural retirement:** `src/DrHook/` directory deleted; `DrHook.Mcp` references `DrHook.Engine` exclusively; `Microsoft.Diagnostics.Tracing.TraceEvent` (EventPipe parsing) moved into `DrHook.Engine`.
- **`Microsoft.Diagnostics.NETCore.Client` (managed) + `libdbgshim` (native asset)** remain as the only diagnostics dependencies, both admitted per ADR-009. No `netcoredbg`.

### What 1.8.2 does NOT carry

- `drhook_step_test` still wired (engine path returns "not yet ported"). ADR-007 Phase 7 removes it entirely.
- Stale `[Description]` strings on some MCP tools still reference netcoredbg. ADR-007 Phase 7 cleans these.
- Cross-platform validation: only macOS/arm64 has been validated. `DrHook.Mcp` bundles all 7 RIDs; per-platform probe runs are ADR-007 Phase 9.

### Substrate posture at 1.8.2

- `DrHook.Engine` substrate: 4,071 LOC (BCL + P/Invoke + source-gen COM, single managed dep, per-RID native NuGet).
- `DrHook.Mcp`: 972 LOC (17-method stepping + processes/snapshot tools).
- 47 `DrHook.Engine.Tests` unit tests pass.
- 40 PoC probes (02–40) in `poc/drhook-engine/`: 39 PASS + 1 documented PARTIAL (probe 05 — RESOLVED by probe 06).
- 52 finding documents in `poc/drhook-engine/findings/` recording substrate-validation history.
- 85 fixture files in `poc/drhook-engine/fixtures/` — evidence archive established.
- Mercury substrate posture unchanged from 1.8.0.

### What's next

[ADR-007](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) (Proposed 2026-05-23) sequences production-suitability: teardown + concurrency hardening, test-runner debugging without env-flag tricks, integration-test mechanism characterization, cross-platform validation campaign. Nine phases, four stress dimensions, Rider as macOS reference oracle, `EngineAnomaly` infrastructure for surprise capture.

### References

- [docs/releases/1.8.2.md](docs/releases/1.8.2.md) — full release narrative
- [docs/adrs/drhook/ADR-006-drhook-engine.md](docs/adrs/drhook/ADR-006-drhook-engine.md) — Accepted; Phase 3 substrate closes at this release
- [docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md](docs/adrs/drhook/ADR-007-teardown-concurrency-test-debug.md) — Proposed
- [poc/drhook-engine/findings/](poc/drhook-engine/findings/) — substrate-validation findings 11 + 50 also corrected in this release (false-provenance audit retired `.local-dbgshim/`)

---

## [1.8.1] - 2026-05-22

**Headline:** `DrHook.Mcp` stepping path switched from netcoredbg-DAP to `DrHook.Engine`. First 1.8.x substrate-discipline release.

### What 1.8.1 carries

- All 17 stepping MCP tools now drive ICorDebug directly via `DrHook.Engine.DebugSession`. No `netcoredbg` subprocess, no DAP over stdio.
- Substrate work that enabled the switchover (validated by probes 02–32 at write time, all green on macOS/arm64):
  - Continue-loop + stopping-event model + clean detach (probes 02–10)
  - Metadata + breakpoints + stepping + stack frames + variables (probes 11–18)
  - Func-eval — the netcoredbg deadlock isn't a platform limit (probes 19–21)
  - Conditional breakpoints + general member resolution via Roslyn walker (probes 22–25)
  - Exception breakpoints + func-eval at exception stops (probes 26–27)
  - `BreakpointPolicy` unifying conditional / logpoint / hit-count / fault as four configs of one type (probes 28–30)
  - `DebugSession.Pause` + persistent exception filter (probes 31–32)

### What 1.8.1 does NOT carry

- `src/DrHook/` (the netcoredbg-DAP project) still on disk in 1.8.1 — retired in 1.8.2.
- `drhook_step_test`: engine path returns "not yet ported" (the `VSTEST_HOST_DEBUG` testhost-PID-discovery dance from the netcoredbg version is not in `DrHook.Engine`).
- Object-inspection substrate beyond primitive locals — lands in 1.8.2 (probes 35–40).

### References

- [docs/releases/1.8.1.md](docs/releases/1.8.1.md)
- Commit `ba9d8ca` — the switchover commit
- [poc/drhook-engine/findings/](poc/drhook-engine/findings/) — probe outcomes 02–32

---

## [1.8.0] - 2026-05-17

**Headline:** Cognitive-layers entry point. The 1.7.x substrate-hardening line closes here. **1.8.0 is the boundary between substrate work and cognitive work** — not a production-hardening release. No new substrate features. The version bump marks the milestone explicitly: substrate-complete; cognitive-layers begin.

### What 1.8.0 carries

Full substrate-hardening arc through 1.7.x (cycle 6 → cycle 10 r4 + truthy r1 + WGPB step C). All 18 Mercury ADRs through ADR-044 are Completed or explicitly Deferred. Cumulative substrate-failure discipline: **0 substrate failures across 8,564 unique query × substrate executions** on the 1.7.x line.

Three paired production validations on the same 1.7.57 substrate generation:
- Cycle 10 r4 — 21.3 B full Wikidata in **23 h 57 m** on a single M5 Max (2026-05-13)
- Truthy r1 — 8.17 B truthy Wikidata in **14 h 13 m** (apples-to-apples vs WDBench / QLever / Virtuoso published numbers, 2026-05-14)
- WGPB step C — ~150 M reduced-truthy Wikidata + 849/850 WGPB queries in **4 m 30 s + 4 m 43 s** (paired vs MillenniumDB-published, 2026-05-16)

Plus the post-cycle-10 close-out arc (1.7.65 → 1.7.74) shipping ADR-029 (four-profile matrix), ADR-040/041/042 (substrate host-portability), ADR-043 (metric emission decoupling), ADR-044 (SPARQL literal canonicalization), and the 1.7.70 → 1.7.72 dogfood-discovered correctness fixes.

### Substrate posture at 1.8.0 cutover

- W3C SPARQL 1.1 Query: 421 / 421 (100 %)
- W3C SPARQL 1.1 Update: 94 / 94 (100 %)
- W3C SPARQL 1.1 Syntax: 103 / 103 (100 %)
- W3C Turtle / TriG / N-Triples / N-Quads / RDF-XML: 984 / 984 (100 %)
- W3C JSON-LD 1.1: 461 / 461 + 6 intentional skips (100 % of in-scope)
- Mercury test suite: **4,522 passed / 0 failed / 6 skipped**

### What 1.8.x begins

See `docs/roadmap/cognitive-layers.md`. Per-layer summary:

- **Lucy** — deep semantic memory layered on Mercury (replaces ad-hoc `mercury-mcp` patterns with structured EEE-disciplined semantic-memory layer).
- **James** — orchestration with pedagogical guidance; structurally closes the `observability-discipline-systematic-not-reactive` meta-pattern via periodic substrate audits as behavior.
- **Mira** — surface/interaction layer across CLI / chat / IDE extensions.
- **Sky** — integrated agent surface, persistent cognitive-partner identity across sessions.

And parallel substrate work:
- **DrHook engine BCL-only rewrite** — first 1.8.x substrate-discipline task. Restores substrate-independence by replacing netcoredbg + Microsoft.Diagnostics.NETCore.Client with pure BCL.
- **Minerva** — LLM inference substrate continues BCL-only development.

### References

- [`docs/releases/1.8.0.md`](docs/releases/1.8.0.md) — full release narrative with the ADR completion table and substrate-completion arc
- [`docs/roadmap/cognitive-layers.md`](docs/roadmap/cognitive-layers.md) — what 1.8.x cognitive-layer work sequences toward Sky Omega 2.0
- [`docs/roadmap/production-hardening-1.8.md`](docs/roadmap/production-hardening-1.8.md) — the roadmap that sequenced 1.7.x; closes here

### Migration

No code-level migration from 1.7.74 → 1.8.0 — this is a version-marker release. All 1.7.74 functionality is present and unchanged. ADR-044's legacy-store migration runbook (export → bulk-load for stores written under 1.7.69 → 1.7.72 with escape-containing literals) remains the only outstanding operator-side migration; that's documented in [`MERCURY.md`](MERCURY.md) "Upgrade notes" section.

---

## [1.7.74] - 2026-05-17

**Headline:** [ADR-043](docs/adrs/mercury/ADR-043-metric-emission-decoupling.md) Metric Emission Decoupling shipped — bounded staleness for live observability under shared-disk pressure. Cycle 9 trigram drain's 2+ hour `rebuild.jsonl` staleness symptom (workload mmap I/O queue saturation starving small metric writes) is structurally bounded by a three-part fix: periodic explicit `FileStream.Flush()` on the JSONL writer (5s default), `MetricEmissionThrottle` helper applied at the merge emit site, and `ProgressEmissionMinInterval` default lowered 30s → 5s for the rebuild/drain emit sites (which already had time-based gating). Operator runbook for the separate-disk `--metrics-out` pattern published in `docs/operations/`. Additionally: `observability-discipline-systematic-not-reactive` limit Resolved at the 1.8.0 boundary — structural cure lives in James (the cognitive orchestrator); Martin mitigates manually until James is active in 1.8.x.

### Added

- **`src/Mercury/Diagnostics/MetricEmissionThrottle.cs`** — new static class for time-based emission throttling. `ShouldEmit()` returns true at most once per `minInterval`; atomic `Interlocked.CompareExchange` on the last-emit timestamp resolves concurrent callers to exactly one true per interval. `Reset()` forces the next call to return true regardless of interval (for end-of-phase emissions). 7 unit tests in `MetricEmissionThrottleTests`.
- **`docs/operations/runbook-metrics-disk-separation.md`** — new operator-facing runbook explaining when + how to route `--metrics-out` to a physically separate disk for runs > 1 hour. Covers macOS / Linux / Windows configuration + verification procedure.

### Changed

- **`src/Mercury/Diagnostics/JsonlMetricsListener.cs`** — added `_flushTimer` (mirrors existing `_stateTimer` pattern). Default 5s flush cadence, configurable via constructor `flushInterval` parameter (`TimeSpan.Zero` opts out). Calls `_writer.BaseStream.Flush()` under `_gate`. Does NOT call fsync — the OS page cache is "the file" from the perspective of `tail -f` and any in-flight reader.
- **`src/Mercury/Storage/SortedAtomStoreExternalBuilder.cs`** — `MergeAndWrite` paired the existing records-based gate (`recordsProcessed % MergeProgressEmissionInterval == 0`) with the new time-based `MetricEmissionThrottle` (5s default via `MergeProgressTimeInterval`). Emits on either gate, whichever fires first; throttle resets after each emit.
- **`src/Mercury/Storage/QuadStore.cs`** — `ProgressEmissionMinInterval` default lowered 30s → 5s. The rebuild + drain emit sites already used this for time-based gating; the lower default matches the merge-side throttle and bounds live JSONL tail-to-real-time staleness at the metric-emission layer.

### Resolved limits

- **`metric-emission-backpressure-on-shared-disk`** — surfacing trigger for ADR-043. Resolved by this release.
- **`observability-discipline-systematic-not-reactive`** — category error (reactive attention is fundamentally reactive). Resolved at the 1.8.0 boundary; structural cure lives in James (Sky Omega 2.0); Martin's working model in the interim is manual mitigation rather than relying on the agent's reactive attention.

### Validation

- Full Mercury test suite: **4,522 / 0 failed / 6 skipped** (was 4,515 baseline pre-ADR-043; +7 from `MetricEmissionThrottleTests`).
- W3C SPARQL 1.1 conformance: unchanged.
- No existing test relied on the 30s `ProgressEmissionMinInterval` default; tests that need specific timing already set the value explicitly.

---

## [1.7.73] - 2026-05-17

**Headline:** [ADR-044](docs/adrs/mercury/ADR-044-sparql-update-literal-canonicalization.md) ships — SPARQL literal escape canonicalization closes the cross-format-ingestion asymmetry surfaced by the 1.7.72 fix's downstream investigation. Every SPARQL source-literal materialization site (INSERT/DELETE DATA, INSERT/DELETE WHERE template, pattern object positions, FILTER literal arguments, BIND literal arguments) now routes through `LiteralForm.Canonicalize` / `CanonicalizeContent`, producing the same wrapped-decoded form Turtle/N-Triples/N-Quads/TriG already store. Same logical RDF triple ingested via any path → byte-identical atoms. Pre-existing `FilterEvaluator.CompareEqual` wrap-vs-unwrap String equality bug brought into scope and fixed in the same release: equality now compares lexical form + lang tag + datatype per SPARQL spec, normalizing the asymmetry between wrapped bound values (from store) and unwrapped filter-parsed literals. The motivating ADR-044 case — `FILTER(?o = "a\"b")` against a Turtle-loaded literal "a\"b" — now returns the row instead of zero rows.

### Added

- **`src/Mercury/Sparql/Execution/LiteralForm.cs`** — new static helper class. `Canonicalize(span, out string?)` for wrapped literal forms (used by write-side + read-match pattern operators); `CanonicalizeContent(span, out string?)` for unwrapped content (used by FilterEvaluator + BindExpressionEvaluator). Fast path (no `\\`) returns verbatim span (zero alloc); slow path allocates a new immutable string with escape sequences decoded. Decode coverage matches the streaming parsers: `\t \b \n \r \f \" \' \\ \uXXXX \UXXXXXXXX`. Surrogate code points (U+D800..U+DFFF) and code points above U+10FFFF rejected.
- **`tests/Mercury.Tests/Sparql/LiteralFormTests.cs`** — 38 direct unit tests for the helpers covering every escape kind, edge cases (empty, langtag, datatype, triple-quote, ends-with-escaped-quote, single-escaped-quote literal, encoding-collision dedupe), surrogate rejection, and the byte-output convergence assertion (SPARQL `"a\"b"` canonicalizes to the same 5-byte `"a"b"` form Turtle produces).
- **`tests/Mercury.Tests/Sparql/CrossFormCanonicalizationTests.cs`** — 14 cross-form tests validating ADR-044 H1-H4: paired-ingestion atom identity; FILTER `=` / CONTAINS / STRSTARTS / STRENDS / REGEX / unicode-escape-equivalent equality; pattern match in object position; DELETE WHERE; BIND + equality; uncertainty-surface tests (subquery × 2, ASK, CONSTRUCT) all routed through canonicalized operators transparently.

### Changed

- **`src/Mercury/Sparql/Execution/UpdateExecutor.cs`** — `ExpandPrefixedName` now routes literal terms (`term[0] == '"'`) through `LiteralForm.Canonicalize`. Single edit covers Context sites 1-5 (INSERT/DELETE DATA via `GetTermValue`, DELETE WHERE single-pattern fast path, INSERT/DELETE WHERE template via `InstantiateTerm`). ADR-044 Phase 0b consolidation deleted byte-identical `InstantiateTermFromSpan`; six callers redirected to `InstantiateTerm`.
- **`src/Mercury/Sparql/Execution/QueryResults.Patterns.cs`** — `ResolveSlotTerm` canonicalizes at its literal-return point. Covers OPTIONAL pattern matching.
- **`src/Mercury/Sparql/Execution/Operators/MultiPatternScan.cs`** — `ResolveTerm` canonicalizes at its literal-return point. Covers multi-pattern execution.
- **`src/Mercury/Sparql/Execution/Operators/TriplePatternScan.cs`** — `ResolveTermWithStorage` and `ResolveTermForQuery` canonicalize at their literal-return points. Covers single-pattern storage-side resolution and transitive paths.
- **`src/Mercury/Sparql/Execution/Expressions/FilterEvaluator.cs`** — `ParseStringLiteral` canonicalizes the unwrapped literal content via `CanonicalizeContent` before assigning to the `Value`. Filter literal `"a\"b"` now produces the same lexical form as a stored canonical atom for the same logical literal.
- **`src/Mercury/Sparql/Execution/Expressions/FilterEvaluator.cs:CompareEqual`** — **bonus fix discovered during Part 4 validation**: String equality changed from raw `StringValue.SequenceEqual` to `GetLexicalForm().SequenceEqual && GetLangTagOrDatatype().SequenceEqual`. Normalizes wrap-vs-unwrap (bound `"abc"` vs filter-parsed `abc`) while preserving SPARQL-spec language-tag and datatype distinguishability (`"abc"@en` ≠ `"abc"@de`, `"5"^^xsd:integer` ≠ `"5"^^xsd:double`).
- **`src/Mercury/Sparql/Execution/Expressions/BindExpressionEvaluator.cs`** — `ParseStringLiteral` canonicalizes content via `CanonicalizeContent`. For `@lang` / `^^<datatype>` paths, builds the wrapped canonical form `"{decoded}"@<lang>` / `"{decoded}"^^{datatype}` so bound values match canonical stored atoms in subsequent pattern matches.

### Migration

Legacy stores created under Mercury ≤ 1.7.72 that received `INSERT DATA` / `INSERT WHERE` writes containing literals with escape sequences (`\"`, `\\`, `\n`, etc.) hold those literals in *verbatim* form (escape sequences preserved as two-character pairs). Such stores remain *queryable* under 1.7.73 — the `LastIndexOf('"')` boundary-detection logic from 1.7.72 handles both verbatim and canonical atom forms transparently — but the verbatim atoms and any new canonical writes coexist as distinct atom IDs for the same logical literal. To converge a legacy store on the canonical form, export to N-Triples (which uses the canonical lexical form) and bulk-load into a fresh store:

```bash
mercury export <legacy-store> --format=nt > out.nt
mercury bulk-load <new-store> out.nt
```

After re-load, every triple is interned via the streaming-parser path with canonical form. Newly-created stores under 1.7.73 produce canonical atoms by construction; no migration needed.

### Validation

- Full Mercury test suite: **4,515 / 0 failed / 6 skipped** (was 4,463 baseline pre-ADR-044; +52 net additions = 38 `LiteralFormTests` + 14 `CrossFormCanonicalizationTests`).
- W3C SPARQL 1.1 Query conformance: 421/421 (no regression).
- W3C SPARQL 1.1 Update conformance: 94/94 (no regression).
- No existing test relied on the buggy `CompareEqual` `SequenceEqual` behavior — equality fix passes the regression bar.

ADR-044 hypothesis closure:
- H1 (atom identity across ingestion paths) — closed by `TurtleThenSparqlInsertOfSameLogicalTriple_ProducesSingleAtomForObject`.
- H2 (LastIndexOf handles both legacy verbatim and new canonical) — closed by the full suite (4,463 baseline tests including the 1.7.72 verbatim-form tests) remaining green.
- H3 (legacy migration via export + bulk-load) — the export+bulk-load path is documented but not test-automated; deferred to its own test if needed.
- H4 (cross-form FILTER mismatch closed) — closed by 14 cross-form tests including the 6 FILTER shapes, all returning the expected row when canonicalization + equality fix are both in place.

---

## [1.7.72] - 2026-05-17

**Headline:** Fix — `Value.GetLexicalForm()` and `Value.GetLangTagOrDatatype()` now use `LastIndexOf('"')` to skip escaped quotes inside literals. The previous `IndexOf('"')` stopped at the first escaped `\"`, returning a truncated lexical form. This silently broke CONTAINS, STRSTARTS, STRENDS, UCASE, LCASE, REGEX (and any FILTER predicate using `GetLexicalForm`) for any literal containing `\"` — including the recall-discipline rule's `rdfs:comment` inserted earlier this session to teach `text:match` over `CONTAINS`. The deeper irony: the lesson about how to recall efficiently was itself unfindable via recall, because the test data contained `\"term\"` escape sequences. Surfaced during dogfood verification immediately after 1.7.71 (property-list shorthand fix) shipped.

### Fixed

- **`src/Mercury/Sparql/Execution/Expressions/FilterEvaluator.cs Value.GetLexicalForm()`** — replaced `StringValue.Slice(1).IndexOf('"')` with `StringValue.LastIndexOf('"')`. The legitimate closing quote of an RDF literal is always the *last* `"` before any language tag or datatype suffix; escaped `\"` inside the literal must not be mistaken for the closing quote.
- **`Value.GetLangTagOrDatatype()`** — same fix, same rationale (finds `@en` / `^^<type>` after the actual closing quote).

### Approach

The peer implementation `GetLexicalForm` in `QueryResults.Modifiers.cs:916` was already using `LastIndexOf` correctly — this was a divergence between two parallel implementations where one had the escape-handling logic and the other didn't. Brought the FilterEvaluator path in line with the QueryResults.Modifiers path.

### Validation

- Full Sparql test suite: **1,591 passed, 0 failed**.
- End-to-end repro confirmed: `INSERT DATA { ... "before \"escape\" after-needle" ... }` followed by `FILTER(CONTAINS(STR(?c), "after-needle"))` now returns the matching row. Before the fix, the same query returned no results because `GetLexicalForm` truncated at the first `\"`.
- W3C SPARQL 1.1 Query conformance unchanged at 421/421. The suite does not exercise CONTAINS/STRSTARTS against literals containing escape sequences — another coverage gap (companion to the property-list-shorthand-in-GRAPH gap noted in 1.7.71).

### Open follow-ups (Tier 2, not blocking release)

- Computed-projection rendering bug: `SELECT (STRLEN(?c) as ?n) ...` and similar SUBSTR / aggregate forms render empty bindings via both MCP and HTTP surfaces. Separate from this fix; needs investigation.
- MCP result truncation: long `SELECT ?s ?c` queries appear to truncate at ~6 rows in the MCP rendering layer even when the underlying result set is larger (verified via COUNT(*) returning 223 vs SELECT returning 6). Separate from this fix; needs investigation.

## [1.7.71] - 2026-05-17

**Headline:** Fix — GRAPH-clause parser now handles property-list shorthand `;` continuations. The non-GRAPH parser (`TryParseTriplePattern`) handled `;` correctly all along, but the GRAPH-clause parser (`ParseGraph` in `SparqlParser.Clauses.cs`) is a separate code path that silently dropped second-and-subsequent `;`-chained patterns. Bug surfaced 2026-05-17 during dogfood verification of the new `<urn:sky-omega:discipline:recall>` triple inserted to teach `text:match` over `CONTAINS`; root cause located by three-surface localization (MCP / CLI REPL / HTTP all dropping the binding identically) followed by a parser diagnostic test that counted `GraphClause.PatternCount`.

### Fixed

- **`SparqlParser.Clauses.cs ParseGraph`** — added `while (Peek() == ';')` continuation handler to both pattern-parsing loops (the main loop and the nested-group inline loop), mirroring the existing handler in `SparqlParser.cs TryParseTriplePattern` lines 629-657. Inside `GRAPH { ... }`, the parser now correctly emits a `TriplePattern` for each predicate-object pair when `;` shorthand is used, with the shared subject preserved.

### Added

- **`tests/Mercury.Tests/Sparql/SparqlParserTests.cs`** — two diagnostic / regression tests:
  - `Select_PropertyListShorthand_ProducesTwoTriplePatternsWithDistinctObjects` (parser-only, non-GRAPH case). Confirms the main BGP parser handles `;` correctly — passing both before and after the fix.
  - `Select_PropertyListShorthandInGraphClause_ProducesTwoTriplePatterns` (parser-only, GRAPH case). Was failing before the fix (Expected: 2, Actual: 1), now passes.

### Validation

- Full Mercury test suite: **4,459 passed, 6 W3C-corner skipped (pre-existing), 0 failed**.
- Sparql-filtered suite: 1,591 passed, 0 failed.
- End-to-end CLI repro via fresh source build: `?o1` and `?o2` both render in result table.
- W3C SPARQL 1.1 Query conformance unchanged at 421/421. The W3C suite does not exercise property-list shorthand inside `GRAPH` blocks chained beyond a single triple — observation worth filing for future conformance-coverage review.

## [1.7.70] - 2026-05-17

**Headline:** Storage profile surfaced in `:stats` and `mercury_stats`. After the ADR-029 matrix-completion arc (1.7.65 → 1.7.69) shipped four distinct storage profiles, knowing the active profile during a long REPL or MCP session has real value — different mutation semantics, temporal capabilities, and acceptable operations per profile. The profile was already printed at REPL startup but never resurfaced.

### Added

- **`StoreStatistics.Profile`** (`Mercury.Abstractions/Results.cs`) — new `StoreProfile` property on the public statistics record.
- **`:stats` REPL command** now reports `Profile: <name>` at the top of the Store Statistics section, aligned with the existing 19-character labels.
- **`mercury_stats` MCP tool** reports the same `Profile: <name>` field at the top of its output; tool description updated to mention profile.

### Changed

- **`SparqlEngine.GetStatistics`** populates `Profile` from `store.Schema.Profile`.
- **`MercuryTools.Stats`** (MCP) prepends `Profile: <name>` to the existing output.
- **`TestSessionHelper.GetStatistics`** mirrors the `SparqlEngine` update so REPL-test fixtures see the profile too.

### Validation

- 93 REPL + Stats-filtered tests green; full solution build clean (0 warnings, 0 errors).
- No existing tests reference `:stats` output format, so no test updates required.

## [1.7.69] - 2026-05-16

**Headline:** ADR-029 post-completion refactor. `BTreeFile` extracted to `Mercury.Runtime` as the substrate-level B+Tree-on-mmap building block. The four concrete index classes that closed the ADR-029 matrix yesterday all converged on byte-identical FileStream/mmap/PageCache/AllocatePage/SaveMetadata/Dispose boilerplate — that block is now a single `BTreeFile` field, ~150 lines per class shorter. Each index retains its profile-specific surface (key layout, entry layout, comparison, mutation semantics, split logic, query enumerator). 592 Storage tests green; 4454 total Mercury tests green; zero behavioral changes.

### Naming

The infrastructure block is `BTreeFile` — "A single B+Tree's persistent home on disk." User caught the original `MmapBackedBTreeInfra` working name with: *"I think you discovered an infrastructural building block that deserves a better semantic name than what the suffix Infra suggests? What is it? What is its purpose? What does it represent?"* — `BTreeFile` names what the thing **is** rather than how it relates to other things. Naming lesson saved.

### Added

- **`src/Mercury.Runtime/BTreeFile.cs`** (~290 lines, `public sealed unsafe class`). The substrate-level B+Tree-on-mmap building block. Owns FileStream + MemoryMappedFile + MemoryMappedViewAccessor + pinned base pointer + LRU page cache + 32 B metadata header (RootPageId, NextPageId, EntryCount, MagicNumber). Public surface: `BasePtr`, `RootPageId` (settable), `NextPageId`, `EntryCount`, `MagicNumber`, `DeferMsync`, `AllocatePage()`, `GetPagePointer<T>(pageId)`, `FlushPage()`, `Flush()`, `SaveMetadata()`, `IncrementEntryCount()`, `Reset()`, `Dispose()`. Constructor accepts a fresh-file `initRoot` callback so consumers initialize page 1 (root leaf) through their own profile-specific page-header struct. Magic-number mismatch on existing files raises `InvalidDataException` — opening a Cognitive store as Reference (etc.) fails loudly rather than corrupting through mismatched key layouts.

### Changed

- **`PageCache` relocated** from `src/Mercury/Storage/PageCache.cs` to `src/Mercury.Runtime/PageCache.cs`. Namespace changed from `SkyOmega.Mercury.Storage` to `SkyOmega.Mercury.Runtime`. Visibility changed from `internal sealed unsafe class` to `public sealed unsafe class` so `BTreeFile` and downstream consumers can reference it.
- **`src/Mercury.Runtime/Mercury.Runtime.csproj`** — added `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` so `PageCache` and `BTreeFile` can compile.
- **`TemporalQuadIndex`** (1394 → ~1180 lines) — boilerplate replaced with single `BTreeFile _file` field. `GetPage` wraps `_file.GetPagePointer<TemporalBTreePage>` to preserve the DEBUG page-access counter. Page struct uses `BTreeFile.PageSize`. `Clear()` / `Dispose()` / `Flush()` / `SetDeferMsync()` / `QuadCount` all delegate.
- **`VersionedQuadIndex`** (854 → ~580 lines) — same delegation pattern. Page struct uses `BTreeFile.PageSize`. Mutation semantics (RDF idempotency on live + un-delete-on-soft-deleted) preserved.
- **`ReferenceQuadIndex`** (779 → ~620 lines) — same delegation pattern. Sort-insert fast path (`BeginAppendSorted` / `AppendSorted` / `EndAppendSorted`) preserved. Page struct uses `BTreeFile.HeaderBytes`.
- **`MinimalQuadIndex`** (632 → ~480 lines) — same delegation pattern. RDF set semantics (silent duplicate no-op) preserved. Page struct uses `BTreeFile.HeaderBytes`.
- **`tests/Mercury.Tests/Storage/PageCacheTests.cs`** — `using SkyOmega.Mercury.Storage` → `using SkyOmega.Mercury.Runtime` (PageCache moved namespaces).

### Validation

- 592 Storage tests green (same count as 1.7.68; no regressions).
- 4454 total Mercury tests pass; 6 W3C-corner skipped (pre-existing); 0 failed.
- File-format magic mismatch detection still verified at construction (every profile passes its own magic to `BTreeFile`; mismatched magic raises `InvalidDataException`).

### Architecture note

`BTreeFile` lives in `Mercury.Runtime` alongside `ProcessMemoryProbe`, `DiskSpaceGuard`, `TempPath`, and now `PageCache`. The placement question — *"Where should the implementation reside? I think we a natural place for it?"* — answered itself: Mercury.Runtime is the pure-infrastructure layer with no RDF / SPARQL domain concepts. `BTreeFile` doesn't know what an RDF triple is; it knows about pages, pointers, file capacity, and metadata headers. That's the substrate, not the application.

## [1.7.68] - 2026-05-16

**Headline:** ADR-029 fully closed. Minimal profile shipped as the final matrix-completion gesture. All four profiles now operate as distinct concrete index implementations — Cognitive's `TemporalQuadIndex` (88 B entries), Graph's `VersionedQuadIndex` (64 B), Reference's `ReferenceQuadIndex` (32 B), Minimal's `MinimalQuadIndex` (24 B) — per the no-behavior-flags rule (`feedback_no_behavior_flags.md`, 2026-05-16). Four release bumps in one day (1.7.65 / 1.7.66 / 1.7.67 / 1.7.68) closed the matrix.

### Added

- **`MinimalQuadIndex`** (`src/Mercury/Storage/MinimalQuadIndex.cs`, ~530 lines) — B+Tree implementation for the Minimal profile. 24 B leaf entries (Primary + Secondary + Tertiary; no Graph dimension), 32 B internal entries (24 B separator + 8 B child pointer), 681 entries per 16 KB leaf page. Single sort order (P → S → T). File magic `0x4D494E494D414C00` ("MINIMAL\0") — distinct from all other profile magics so cross-profile mismatch is detected at metadata load.
- **`MinimalKey`** struct (24 B, Pack=1) — three longs (Primary, Secondary, Tertiary). No graph atom ID.
- **`MinimalQuad`** projection + **`MinimalQuadEnumerator`** (zero-allocation, struct).
- **`QuadStore._gspoMinimal`** field + constructor dispatch for `StoreProfile.Minimal`.
- **`_minimalBulkActive`** flag (same shape as `_referenceBulkActive`) — guards the BeginBatch/AddCurrentBatched/CommitBatch lifecycle for Minimal.
- **`AddMinimalBulkTriple`** — rejects non-empty graph spans at the API boundary with a ProfileCapabilityException; writes via `_gspoMinimal.AddRaw(s, p, o)`.
- **`QueryMinimalCurrent`** — rejects non-empty graph constraints, queries the single GSPO index, wraps the resulting `MinimalQuadEnumerator` in a `TemporalResultEnumerator`.
- **`TemporalResultEnumerator` Minimal branch** — fourth backing enumerator (`_minimalEnumerator`) + `_isMinimal` flag, new constructor accepting `MinimalQuadIndex.MinimalQuadEnumerator`. `MoveNext` + `Current` dispatch. Projected `ResolvedTemporalQuad` uses `ReadOnlySpan<char>.Empty` for the graph (Minimal stores no graph dimension); temporal fields synthesized like Reference / Graph.
- **8 storage-layer tests** in `MinimalQuadIndexTests.cs` (layout invariants, basic add+query, idempotent add, page split at >681 entries, persistence, Clear, specific-tertiary query).
- **9 E2E tests** in `QuadStoreMinimalProfileTests.cs` (open with persisted schema, batched-add round-trip, idempotent add, named-graph-in-add rejection, named-graph-in-query rejection, direct-Add() rejection, AS_OF rejection, persistence across reopen, RebuildSecondaryIndexes no-op).
- **`docs/validations/adr-029-minimal-profile-2026-05-16.md`** — validation doc.

### Changed

- **`QuadStore.RebuildSecondaryIndexes`** — Minimal branch: transitions state to Ready and returns (no secondaries to rebuild; Minimal has only GSPO).
- **`QuadStore.CommitBatch` / `RollbackBatch`** — Minimal branches: no WAL marker, no sorter cleanup, just release the writer lock + flush the single GSPO index on commit.
- **`QuadStore.Query` + `QueryCurrentWithCandidates`** — Minimal dispatch added; AS_OF / Range queries reject with Minimal-specific messages.
- **`QuadStoreProfileDispatchTests.Minimal_OpenThrowsNotSupported`** renamed to `Minimal_OpensSuccessfullyWithPersistedSchema` — the throw-assertion retired because Minimal is now dispatched.
- **`mercury --help`** — `--profile` documentation updated to `<Cognitive|Graph|Reference|Minimal>` with a note that all four ship.
- **`docs/adrs/mercury/ADR-029-store-profiles.md`** status field updated to reflect Minimal as Completed alongside Graph.

### Validation

- 592 Storage tests green (575 + 17 new for Minimal). Zero regressions across Cognitive / Graph / Reference paths.
- File-format magic mismatch detection verified at LoadMetadata (cross-profile open fails with `InvalidDataException`).

### Cumulative ADR-029 matrix-completion arc (2026-05-16)

| Version | Slice |
|---|---|
| 1.7.65 | Graph commit 1: `VersionedQuadIndex` types + storage tests |
| 1.7.66 | Graph commit 2: `QuadStore` session-API + query path integration |
| 1.7.67 | Graph commit 3: bulk-load + `RebuildSecondaryIndexes` + CLI |
| 1.7.68 | Minimal slice: `MinimalQuadIndex` + `QuadStore` + CLI + tests |

### ADR-029 status summary (post-completion)

| Profile | Concrete index | Entry size | Status |
|---|---|---:|---|
| Cognitive | `TemporalQuadIndex` | 88 B | Completed (1.7.27-1.7.30) |
| Graph | `VersionedQuadIndex` | 64 B | Completed (1.7.65-1.7.67) |
| Reference | `ReferenceQuadIndex` | 32 B | Completed (1.7.27-1.7.30) |
| **Minimal** | **`MinimalQuadIndex`** | **24 B** | **Completed (1.7.68, today)** |

### Post-completion refactoring opportunity (deferred)

With all four profiles shipping, the post-implementation analysis the user authorized in the chat ("look for shared behavior; refactor only when straightforward") becomes possible. Candidates worth a separate review pass: `TemporalResultEnumerator`'s four-way flag discriminator and the page-cache/mmap-base setup that repeats across the four index classes. Both are deferred to a future "ADR-029 post-completion refactor" slice; today's commit doesn't touch them.

## [1.7.67] - 2026-05-16

**Headline:** ADR-029 Graph profile **Commit 3 of 3** — bulk-load + `RebuildSecondaryIndexes` + CLI integration. ADR-029 status updated to **Completed** for Graph alongside Cognitive and Reference. Three of four ADR-029 profiles now ship as concrete, distinct index implementations (Cognitive's TemporalQuadIndex, Graph's VersionedQuadIndex, Reference's ReferenceQuadIndex); Minimal remains deferred. Matrix-completion gesture closed in one day across 1.7.65 → 1.7.67 (three releases).

### Added

- **`RebuildGraphSecondaryIndexes`** in `QuadStore` — scans `_gspoGraph` as primary; rebuilds GPOS / GOSP / TGSP / trigram via the random-insert `AddRaw` path. Mirrors `RebuildReferenceSecondaryIndexes` structure but spans 4 targets (vs Reference's 2) and writes through `VersionedQuadIndex` with no temporal arguments.
- **`RebuildGraphIndex`** helper — per-target scan-and-fill with deferred-msync (`SetDeferMsync(true)` → AddRaw loop → Flush → `SetDeferMsync(false)`). Mirrors `RebuildIndex` (the Cognitive path) but consumes `VersionedQuad` and remaps via a (g, s, p, o) → target (Graph, Primary, Secondary, Tertiary) tuple lambda.
- **`Graph_BulkLoadAndRebuild_PopulatesAllSecondaryIndexes`** test — exercises the bulk-load workflow end-to-end: open in bulk mode, BeginBatch/AddCurrentBatched/CommitBatch (primary GSPO only written inline), `RebuildSecondaryIndexes`, then predicate-bound (GPOS), object-bound (GOSP), and subject-bound (GSPO) queries all return correct counts.
- **`docs/validations/adr-029-graph-profile-2026-05-16.md`** — validation doc covering layout (32 B key + 64 B entry, 255 entries per page), mutation semantics, profile-boundary checks, all three commits across 1.7.65 → 1.7.67, E2E test inventory.

### Changed

- **`RebuildSecondaryIndexes`** — Graph profile branch replaces the "throw with guidance" Commit-2 placeholder with a real dispatch to `RebuildGraphSecondaryIndexes`. Reference + Cognitive branches unchanged.
- **`QuadStoreGraphProfileTests.Graph_BulkLoadRebuildSecondaryIndexes_ThrowsWithGuidance`** renamed to `Graph_BulkLoadAndRebuild_PopulatesAllSecondaryIndexes` and rewritten to exercise the positive bulk-load + rebuild path.
- **`mercury --help`** — `--profile` documentation updated from `<Cognitive|Reference>` to `<Cognitive|Graph|Reference>` with a note that Minimal is defined but not yet dispatched.
- **`docs/adrs/mercury/ADR-029-store-profiles.md`** status field updated to reflect Graph as Completed: cites the three commits (1.7.65 / 1.7.66 / 1.7.67) and the validation doc.

### Validation

- 575 Storage tests green (11 Graph profile E2E tests including the new bulk-load+rebuild positive test; 14 `VersionedQuadIndex`-layer tests).
- Zero regressions in existing Cognitive + Reference paths.

### ADR-029 status summary

| Profile | Concrete index | Entry size | Status (2026-05-16) |
|---|---|---:|---|
| Cognitive | `TemporalQuadIndex` | 88 B | Completed (1.7.27-1.7.30, validated through 21.3 B Wikidata) |
| **Graph** | **`VersionedQuadIndex`** | **64 B** | **Completed (1.7.65-1.7.67, this slice)** |
| Reference | `ReferenceQuadIndex` | 32 B | Completed (1.7.27-1.7.30, validated through 21.3 B Wikidata) |
| Minimal | — | 24 B (designed) | Deferred — schema declared, no dispatch yet |

### Design notes recorded for the Minimal slice (when it eventually lands)

- Minimal's single GSPO index makes object-only queries full scans. Use case must accept this — or wait for a sibling round to add GPOS to Minimal.
- Minimal entries are 24 B (drops Graph dimension from Reference's key); the `MinimalQuadIndex` will be a new concrete class per the no-behavior-flags rule, not a parameterization of `ReferenceQuadIndex`.
- The post-implementation analysis pass the user authorized (look for genuinely-shared behavior, only refactor if straightforward) happens after Minimal ships — once all four concrete implementations exist.

## [1.7.66] - 2026-05-16

**Headline:** ADR-029 Graph profile **Commit 2 of 3** — `QuadStore` integration. The Graph profile is now functional end-to-end through the session-API + query paths. Open a store with `Profile = StoreProfile.Graph`; `BeginBatch` / `AddBatched` / `CommitBatch` / `QueryCurrent` / `Delete` all work and route through `VersionedQuadIndex`. Temporal queries (AS_OF, Range, AllTime) against Graph profile reject at the API boundary with a Graph-specific ProfileCapabilityException message per ADR-029 Decision 4. Bulk-load + RebuildSecondaryIndexes for Graph throw with explicit guidance — queued for Commit 3.

### Added

- **Graph-profile index fields** in `QuadStore`: `_gspoGraph`, `_gposGraph`, `_gospGraph`, `_tgspGraph` (all `VersionedQuadIndex?`). Null for Cognitive/Reference/Minimal.
- **Constructor dispatch** in `QuadStore`'s profile switch: `StoreProfile.Graph` instantiates four `VersionedQuadIndex` instances + the WAL (same WAL infrastructure as Cognitive — LogRecord shape is shared; temporal fields are zeroed/sentinel for Graph records, costing 24 unused bytes per WAL record but avoiding parallel WAL serialization surface).
- **`SelectOptimalGraphIndex`** — picks GSPO / GPOS / GOSP / TGSP for a Graph-profile query based on bound-dimensions. Mirrors `SelectOptimalReferenceIndex` (no temporal-range branch).
- **`QueryGraphCurrent`** — Graph-profile query entry point. Resolves spans to atom IDs, picks the index, remaps dimensions to (Primary, Secondary, Tertiary), wraps the resulting `VersionedQuadIndex.VersionedQuadEnumerator` in a `TemporalResultEnumerator` for uniform SPARQL consumption.
- **`TemporalResultEnumerator` Graph branch** — third backing enumerator (`_graphEnumerator`) + `_isGraph` flag, new constructor accepting `VersionedQuadIndex.VersionedQuadEnumerator`. `MoveNext` and `Current` dispatch to the Graph branch when `_isGraph` is set. Projected `ResolvedTemporalQuad` synthesizes temporal fields (always-current ValidFrom/MaxValue ValidTo) like Reference, but the `IsDeleted` flag flows through from `VersionedQuad`.
- **11 new tests** in `tests/Mercury.Tests/Storage/QuadStoreGraphProfileTests.cs`: opens Graph store with persisted schema, add+query round-trip, idempotent add, batched-add+commit-populates-all-indexes, soft-delete-hides-from-live-query, re-add-after-delete-un-deletes, persistence across reopen, AS_OF query rejects, Range query rejects, RebuildSecondaryIndexes rejects with guidance, graph-isolation.

### Changed

- **`ApplyToIndexesById`** — profile-aware dispatch. Graph branch calls `_gspoGraph.AddRaw(g, s, p, o)` etc. (no temporal args); trigram indexing inline (same as Cognitive non-bulk path).
- **`ApplyDeleteToIndexesById`** — profile-aware. Graph branch calls `_gspoGraph.DeleteRaw(g, s, p, o)` etc.; returns true if any index reports the entry was live and is now soft-deleted.
- **`RequireWriteCapableProfile`** — relaxed MemberNotNull annotation from the four temporal indexes to just `_wal`. Downstream Apply* methods branch on profile to dispatch to the right index family.
- **`CollectPredicateStatistics`** — profile-aware. Graph branch scans `_gposGraph` via the live-only `Query(-1, -1, -1, -1)` (no temporal time bounds — Graph has no time dimension).
- **`Flush`, `Dispose`, `Clear`** — extended to handle the four `_*Graph` indexes (`?.Flush() / ?.Dispose() / ?.Clear()` patterns).
- **Public `Query`** — Graph branch added before the temporal-profile require. AS_OF with explicit time + Graph = throw; Range / AllTime + Graph = throw. Routes to `QueryGraphCurrent`.
- **Public `QueryCurrentWithCandidates`** — Graph branch added to route candidate-filtered queries through `QueryGraphCurrent`.
- **`RebuildSecondaryIndexes`** — Graph profile rejects with explicit guidance pointing to the Commit 3 implementation slice. Session-API workflows on Graph profile populate all four indexes synchronously via `ApplyToIndexesById` (the `!_bulkLoadMode` branch), so rebuild is unnecessary in that path.

### Validation

- 11 new Graph profile E2E tests green.
- 575 Storage tests green (564 pre-existing + 11 new).
- No regressions in any existing profile path.

### What's queued for Commit 3

- `mercury --create-store --profile Graph` CLI integration + bulk-load via WAL path (the BeginBatch/AddCurrentBatched/CommitBatch programmatic interface works today; CLI bulk-load wires it).
- `RebuildSecondaryIndexes` Graph branch — extract VersionedKey-aware rebuild loop alongside the existing TemporalKey + ReferenceKey rebuild paths. Required for bulk-load durability.
- ADR-029 status update reflecting Graph profile Completed.
- Validation gradient: 1M / 10M Graph profile bulk-load measurement; entry-size verification (64 B on disk per entry).
- STATISTICS.md update.

## [1.7.65] - 2026-05-16

**Headline:** ADR-029 Graph profile **Commit 1 of 3** — substrate types + index class. Closes the matrix-completion gesture: the four ADR-029 profiles (Cognitive, Graph, Reference, Minimal) each get a distinct concrete index implementation per the no-behavior-flags rule (`feedback_no_behavior_flags.md`, 2026-05-16). Cognitive and Reference shipped 1.7.27-1.7.30; Graph lands here; Minimal follows in a later slice.

### Added

- **`VersionedQuadIndex`** (`src/Mercury/Storage/VersionedQuadIndex.cs`, 590 lines) — B+Tree index for the Graph profile. 64-byte entries, single sort order (G → P → S → T), no temporal semantics, no AS_OF queries. Mirrors `TemporalQuadIndex`'s mmap-backed implementation surface (constructor variants, AddRaw / DeleteRaw, Query / QueryAllVersions, Flush / Clear / Dispose, SetDeferMsync, magic-number metadata). Implements `IQuadIndex`.
- **`VersionedKey`** struct (32 B, Pack=1) — `Graph + Primary + Secondary + Tertiary`, same shape as `ReferenceKey`. Lexicographic comparison.
- **`VersionedBTreeEntry`** struct (64 B, Pack=1) — `VersionedKey (32) + ChildOrValue (8) + CreatedAt (8) + ModifiedAt (8) + Version (4) + IsDeleted (1) + Flags (1) + Reserved (2)`. NodeDegree = 255 entries per 16 KB page (vs Cognitive's 185, Reference's 511).
- **`VersionedQuad`** projection struct + **`VersionedQuadEnumerator`** (zero-allocation, struct-not-ref-struct per ADR-011 pattern).
- **14 new tests** in `tests/Mercury.Tests/Storage/VersionedQuadIndexTests.cs`: layout invariants (32 B / 64 B / field order), basic add+query, idempotent re-add (no-op + Version=1), soft-delete + audit query, re-add un-deletes + version bump, page splits at >255 entries, persistence across dispose+reopen, Clear, graph-isolation, wildcards.

### Mutation semantics (the load-bearing design decision per the chat plan)

| Operation | Existing entry state | Behavior |
|---|---|---|
| `AddRaw(G,P,S,T)` | not present | new entry: `Version=1`, `CreatedAt=ModifiedAt=now`, `IsDeleted=false` |
| `AddRaw(G,P,S,T)` | present, `!IsDeleted` | **no-op** (RDF set semantics — `Version` does NOT advance) |
| `AddRaw(G,P,S,T)` | present, `IsDeleted` | un-delete: `Version++`, `ModifiedAt=now`, `IsDeleted=false` |
| `DeleteRaw(G,P,S,T)` | present, `!IsDeleted` | soft-delete: `Version++`, `ModifiedAt=now`, `IsDeleted=true`; returns `true` |
| `DeleteRaw(G,P,S,T)` | missing or `IsDeleted` | returns `false` |
| `Query(...)` (live) | any | filters `IsDeleted=true` |
| `QueryAllVersions(...)` (audit) | any | includes deleted entries |

### What's queued for Commit 2

- `QuadStore.Open` dispatch — instantiate `VersionedQuadIndex` for the four indexes when `_schema.Profile == StoreProfile.Graph`.
- WAL `LogRecord` variants — versioned add / versioned delete records (smaller than temporal variants since no time fields).
- `QueryExecutor` rejects temporal queries (AS_OF, time-range) against the Graph profile at plan time — mirrors Reference's rejection.
- E2E QuadStore tests covering Graph profile through the public API.

### Validation

- 14 VersionedQuadIndex tests green.
- 564 Storage tests green (550 pre-existing + 14 new).
- File-format magic byte `0x4752415048494458` ("GRAPHIDX") distinct from Cognitive's `0x54454D504F52414C` ("TEMPORAL") and Reference's separate format — store-schema mismatch detected at open time.

## [1.7.64] - 2026-05-16

**Headline:** Closes the ADR-040 and ADR-042 substrate-host-portability arc. Three slices in one release: ADR-040 Part 2 (lazy back-buffer allocation), ADR-040 Part 3 (eager per-chunk teardown), ADR-042 Part 5 (host-adaptive MPHF memory-budget check). Both ADRs move Accepted → **Completed**.

### Added

- **`MphfMemoryBudgetEvent`** — one-shot event emitted at `BuildMphfFiles` start. Fields: `AtomCount`, `ProjectedPeakBytes`, `AvailableMemoryBytes`, `MemoryFraction`, `MaxAllowedBytes`, `WithinBudget`, `DecisionLog`. JSONL `phase: "mphf_memory_budget"`. Informational only — substrate proceeds regardless of `WithinBudget` (operator discipline).
- **`IObservabilityListener.OnMphfMemoryBudget`** — no-op default; `JsonlMetricsListener` serializes to JSONL.
- **`ChunkReadAheadBuffer._backCapacity`** field — the intended bufferSize for `_back` when lazily allocated.
- **`ChunkReader.DisposeReadAheadOnExhaustion`** — private helper called from `MoveNextReadAhead` when the chunk drains past EOF.

### Changed

- **`ChunkReadAheadBuffer._back` lazy allocation (ADR-040 Part 2)**. The back-buffer field is initially `Array.Empty<byte>()` (zero-byte sentinel, no per-side cost); `FillBack` replaces it with a real allocation on first refill. For chunks consumed entirely from `_front` before any refill is needed, the second `bufferSize`-byte allocation is never made. Pre-1.7.64 the constructor allocated both `_front` and `_back` upfront unconditionally.
- **`ChunkReadAheadBuffer.Dispose` eager teardown (ADR-040 Part 3)**. Dispose now nulls the `_front` and `_back` references (replacing with the empty sentinel) so GC can reclaim the bufferSize-byte allocations as soon as the disposing ChunkReader's exhausted reference is released. Pre-1.7.64 the byte[] fields stayed referenced until the whole reader was collected at end-of-merge; on a long-skewed merge that held ~8 MB × N chunks alive long past their use.
- **`ChunkReader.MoveNextReadAhead` invokes `DisposeReadAheadOnExhaustion`** when the chunk's stage buffer drains past EOF. The buffer's per-side allocations are freed within the merge loop rather than held resident until the outer end-of-merge `using` cleanup. `Dispose` is idempotent so the outer call still works correctly.
- **`SortedAtomStoreExternalBuilder.BuildMphfFiles` runs a host-adaptive memory check at start** (ADR-042 Part 5). Computes `projectedPeakBytes = atomCount × 4` (the ADR-042 Parts 1+2+3+4 substrate's projection) and compares against `ProcessMemoryProbe.AvailablePhysicalBytes() × MemoryFraction` (default 0.8, overridable via `MERCURY_MPHF_MEMORY_FRACTION` env var). Emits `MphfMemoryBudgetEvent` regardless; non-blocking — substrate proceeds.

### Validation

- 550 Storage tests green.
- End-to-end verified on a 10M-triple bulk-load: both `merge_readahead_budget` AND `mphf_memory_budget` JSONL records emit correctly with the expected fields. 4,443,401 atoms produced, projected 16 MB peak vs 83 GB allowed → "ok: projected=16MB allowed=83483MB" decision.

### ADR-040 cumulative impact (Parts 1+2+3+4 across 1.7.63 → 1.7.64)

| Mechanism | Pre-ADR-040 | Post-ADR-040 |
|---|---|---|
| Per-side readahead buffer | 4 MiB hardcoded | adaptive 256 KiB ↔ 4 MiB via `ProcessMemoryProbe` × 0.25 budget |
| Back-buffer allocation timing | upfront in ctor (always 2× allocations) | lazy in `FillBack` (1× if chunk consumed before refill) |
| Buffer release on chunk exhaustion | held until end-of-merge `Dispose` | per-chunk eager `Dispose` in `MoveNextReadAhead` |
| Host-portability | 128 GB target host only (~31 GiB eager allocation at 21.3 B Wikidata) | adaptive: scales to fit any host within budget fraction |

### ADR-042 status: Completed

With Part 5 shipping, ADR-042 moves Accepted → Completed. The cumulative substrate impact from Parts 1+2+3+4+5 (1.7.60 → 1.7.64):

- In-memory peak at 4 B atoms: ~100 GB → **~15 GB** (Parts 1+3 eliminate level-0 `remaining` + `keyPositions`; Part 2 eliminates persistent ChunkedArray translation).
- GC churn during MPHF: ~770 GB → **0** (Part 4 Span-based GetKey API).
- Persistent translation: 32 GB anonymous-mem ChunkedArray → **16 GB mmap'd `atoms.idx`** (Part 2; kernel-paged, evictable under memory pressure).
- Host-adaptive runtime check: Part 5 emits `mphf_memory_budget` event with `WithinBudget` flag at every build start.

## [1.7.63] - 2026-05-16

**Headline:** ADR-040 Parts 1 + 4 + the shared `ProcessMemoryProbe` infrastructure land. The substrate's merge-phase readahead now adapts its per-chunk buffer size to the host's available physical memory at run start, rather than committing unconditionally to the 4 MiB default. Sized at 21.3 B Wikidata scale on a 128 GB host the eager allocation is ~31 GiB (24 % of RAM); on a 64 GB or 32 GB host the same workload would have crowded out kernel page cache or OOM'd. Adaptive sizing closes this substrate-host-portability gap.

### Added

- **`SkyOmega.Mercury.Runtime.ProcessMemoryProbe`** — host-physical-memory probe. macOS path uses `host_statistics64(HOST_VM_INFO64)` + `sysctlbyname("hw.pagesize")` via P/Invoke; Linux parses `/proc/meminfo`'s `MemAvailable`; Windows uses `GlobalMemoryStatusEx`. Other platforms fall back to `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`. Pure BCL + P/Invoke, no NuGet. Shared infrastructure for ADR-040 and ADR-042 Part 5.
- **`ReadAheadBudgetEvent`** — one-shot event emitted at `MergeAndWrite` start. Fields: `ChunkCount`, `AvailableMemoryBytes`, `MaxReadAheadBytes`, `RequestedBufferSize`, `EffectiveBufferSize`, `ProjectedTotalBytes`, `ReadAheadEnabled`, `DecisionLog`. JSONL `phase: "merge_readahead_budget"`.
- **`IObservabilityListener.OnReadAheadBudget(in ReadAheadBudgetEvent ev)`** — no-op default; `JsonlMetricsListener` serializes to JSONL.
- **`ChunkReadAheadBuffer.MinBufferSize`** = 256 KiB constant. Adaptive sizing halves down to this floor; if even MinBufferSize won't fit the budget, readahead is disabled entirely.
- **`ChunkReadAheadDispatcher.ReadAheadBufferSize`** property — captures the per-side buffer size MergeAndWrite's adaptive sizing decided on, so `ChunkReader` constructs each chunk's buffer at that size.
- 3 smoke tests in `ProcessMemoryProbeTests.cs` (positive value, plausible range, ≥ 1 MB sanity floor).

### Changed

- **`MergeAndWrite`** computes `effectiveBufferSize` at run start via `ProcessMemoryProbe.AvailablePhysicalBytes() × budgetFraction` where `budgetFraction` defaults to 0.25 (overridable via `MERCURY_READAHEAD_BUDGET_FRACTION` env var, range 0–1). Iteratively halves from 4 MiB → 256 KiB until `chunkCount × 2 × bufferSize ≤ maxReadAheadBytes`. If the floor doesn't fit, readahead is disabled and the synchronous fallback path takes over. The decision is logged via `ReadAheadBudgetEvent` regardless of outcome.
- **`ChunkReadAheadDispatcher`** constructor signature extended with `readAheadBufferSize` parameter (defaulted to `ChunkReadAheadBuffer.DefaultBufferSize` for callers that don't care).
- **`ChunkReader` (inside `SortedAtomStoreExternalBuilder`)** constructs each chunk's `ChunkReadAheadBuffer` at `_dispatcher.ReadAheadBufferSize` instead of the hard-coded default.

### Validation

- 550 Storage tests green (547 + 3 new `ProcessMemoryProbe` tests).
- End-to-end verified on a 10M-triple bulk-load: substrate probes 102 GiB available, computes 25.6 GiB budget, accepts 4 MiB default (2 chunks × 2 × 4 MiB = 16 MB ≪ 25.6 GiB). JSONL `merge_readahead_budget` record emitted as specified.
- macOS `ProcessMemoryProbe` returns 106 GiB on a 128 GB host (correctly excluding 22 GB of in-use anonymous memory); BCL fallback returns the full 128 GB total, motivating the macOS-specific path.

### What's queued for next ADR-040 slice

- Part 2 — Lazy back-buffer allocation. `ChunkReadAheadBuffer` constructor allocates only `_front`; `_back` is lazily allocated on first `FillBack` call. Reduces standing footprint when chunks consume their `_front` content before any refill is needed.
- Part 3 — Eager per-chunk teardown. `ChunkReader` disposes its `ChunkReadAheadBuffer` when `IsExhausted` becomes true, rather than waiting for end-of-merge.
- Periodic `ReadAheadFootprintSampleEvent` emission during merge (tracks live buffer allocations).

### ADR-042 Part 5 (host-adaptive validation)

`ProcessMemoryProbe` shipped here unblocks ADR-042 Part 5 — the projected-peak vs available-bytes warning that the MPHF build can now emit before consuming 89-102 GB of RSS on a constrained host. Implementation will follow with the ADR-042 Completed milestone.

## [1.7.62] - 2026-05-16

**Headline:** ADR-042 Parts 2 + 3 — second slice of MPHF construction memory adaptive sizing. Both algorithmic restructures preserve byte-equivalent output (level-by-level placement and translation entries match pre-1.7.62 builds exactly) while eliminating the two largest in-memory allocations of MPHF construction.

Part 3 — Re-hash second pass:
- Pre-1.7.62 the per-level build allocated a `keyPositions = new ChunkedArray<long>(remainingCount)` to store hashed positions across three passes (collide detect → place → translate). At level 0 with N=4B keys this allocation alone was 32 GB.
- 1.7.62 shape: two passes over keys + one linear scan of bit vectors. Pass 1 populates `seen`+`collided` bit vectors only (no positions stored); the placement bit-vector `bv` is derived via bit-vector arithmetic (`bv[w] = seen[w] & ~collided[w]`) in one O(bitCount/64) scan; Pass 2 re-hashes each key and writes its translation entry or bumps it.
- Re-hash cost: ~3 ns/key/pass × N = ~12 s extra CPU at level 0 for 4B keys. Negligible vs the ~50 min level-0 wall-clock.

Part 2 — Mmap-backed streaming translation:
- Pre-1.7.62 the build allocated a `translation = new ChunkedArray<long>(keyCount)` (32 GB persistent at 4B atoms × 8 bytes/long) and returned it as `BuildResult.Translation`; `SortedAtomStoreExternalBuilder.BuildMphfFiles` then wrote it to `atoms.idx` via `MphfTranslationTable.WriteTo` in 1 MB batches.
- 1.7.62 production path: `MphfTranslationTable.CreateForWriting(path, atomCount)` pre-allocates the full `atoms.idx` file (16 byte header + 4 × N bytes data) via `FileStream.SetLength`, mmaps it as ReadWrite, and exposes an `IMphfTranslationSink`. The new `BBHashBuilder.Build(keyCount, maxKeyByteLength, getKey, sink, listener)` overload writes each `(mphf_pos, input_idx)` pair directly to the mmap as positions are assigned. The 32 GB anonymous-memory ChunkedArray is gone; the kernel page cache handles working-set residency under memory pressure.
- File format is unchanged. The pre-1.7.62 `MphfTranslationTable.WriteTo(path, ChunkedArray<long>)` is preserved for tests that use the BuildResult-returning Build overload.

### Added

- **`IMphfTranslationSink`** internal interface in `BBHashBuilder.cs`: pluggable translation-entry receiver, declared once per `(mphf_pos, input_idx)` pair.
- **`BBHashBuilder.Build(long, int, GetKeyDelegate, IMphfTranslationSink, IObservabilityListener?)`** — Span + sink overload that writes to a caller-provided sink and returns just `BBHash` (no `BuildResult.Translation`).
- **`MphfTranslationTable.CreateForWriting(string path, long entryCount)`** — pre-allocates the `atoms.idx` file at full size, mmaps it for ReadWrite, and returns an `MphfTranslationWriter`.
- **`MphfTranslationWriter`** — `IDisposable` wrapper exposing the mmap'd view as an `IMphfTranslationSink` via `AsSink()`. Dispose flushes the mmap.
- One new validation test in `BBHashTests.cs` — `Build_SinkApi_WritesSameEntriesAsChunkedArrayPath` pins that the sink overload writes the same translation entries as the legacy `BuildResult.Translation` path on the same key set + same seed.

### Changed

- **`BBHashBuilder.Build` internals** restructured: extracted private `BuildToSink(...)` worker that takes an `IMphfTranslationSink`; the existing `BuildResult`-returning overload now creates an internal `ChunkedArraySink(translation)` and delegates to `BuildToSink`. Behavior is byte-equivalent to pre-1.7.62 from the caller's perspective.
- **`SortedAtomStoreExternalBuilder.BuildMphfFiles`** switched to the sink-based path: creates `atoms.idx` via `MphfTranslationTable.CreateForWriting` before calling `BBHashBuilder.Build` with the writer's sink. No in-memory ChunkedArray translation; no separate `WriteTo` step after Build.

### Validation

- 16 BBHash/Mphf tests green (15 pre-existing + 1 new sink-based test).
- 547 Storage tests green.
- Output byte-equivalence preserved via the sink-vs-BuildResult equivalence test.

### ADR-042 cumulative impact (Parts 1 + 2 + 3 + 4 shipped 1.7.60 → 1.7.62)

Projected peak MPHF-phase RSS at 4 B atoms:

| Structure | pre-ADR-042 | post-ADR-042 |
|---|---:|---:|
| `remaining = ChunkedList<long>` (level 0 input) | 32 GB | 0 (range iterator) |
| `translation = ChunkedArray<long>` (persistent) | 32 GB | 0 (mmap'd `atoms.idx`) |
| `keyPositions = ChunkedArray<long>` (per-level peak) | 32 GB | 0 (re-hash) |
| Per-call `byte[]` allocations from `GetAtomSpan().ToArray()` | ~770 GB GC churn | 0 (Span API + 64 KB scratch) |
| BitVectors at level 0 (γ=2.0, ~bitCount/8 × 3) | ~3 GB | ~3 GB |
| `bumped` (level 0 → level 1 transient) | ~12 GB | ~12 GB |
| **Total in-memory peak** | **~100 GB** | **~15 GB** |

The `atoms.idx` file (16 GB on disk at 4B atoms) is mmap-backed — pages occupy RAM only when accessed. Under memory pressure the kernel can reclaim them.

Part 5 (`ProcessMemoryProbe` + host-adaptive validation) is shared infrastructure with ADR-040 and is queued for the ADR-040 implementation slice.

## [1.7.61] - 2026-05-16

**Headline:** Defensive scratch sizing for ADR-042 Part 4. The pre-push audit on 1.7.60 caught that the 4 KB scratch buffer sized for "typical Wikidata atoms" was below the practical worst-case bound: Mercury's parsers cap term-output buffers at 16 K chars × max 4 bytes/char UTF-8 = 64 KB. An outlier atom larger than 4 KB would have triggered `ArgumentException` on `CopyTo(scratch)`. 1.7.61 raises the scratch to 64 KB and adds a per-call fallback that returns the source span directly via `(ReadOnlySpan<byte>)keyBytes` when even 64 KB is exceeded (in-practice impossible at parser-bounded scales, defensive belt-and-braces).

### Fixed

- **`BBHashBuilder.Build(long, Func<long, byte[]>, ...)`** legacy wrapper — scratch sized 4 KB → 64 KB, plus a guarded fallback when `keyBytes.Length > scratch.Length` returns the source array directly. Preserves the historical Func<long, byte[]> contract (which accepted arbitrary-size byte[]) without surprise.
- **`SortedAtomStoreExternalBuilder.BuildMphfFiles`** — scratch sized 4 KB → 64 KB. Outlier-path returns `span.ToArray()` via implicit conversion to `ReadOnlySpan<byte>`. Matches Mercury's parser-bounded atom byte-length envelope.

### Audit notes

Pre-push audit verified for **int vs long correctness** across the ADR-042 Parts 1+4 surface:
- `keyCount`, `remainingCount`, `bitCount`, `globalOffset` — all `long`. ✓
- `remaining`, `bumped` — `ChunkedList<long>` (long-indexed). ✓
- `keyPositions`, `translation` — `ChunkedArray<long>` (long-indexed). ✓
- Loop counter `k` — `long`. ✓
- Branch-on-level `(k + 1)` arithmetic — `long`. ✓
- `(int)denseRemaining` cast — bounded by `MaxDenseKeys = 1024` checked before cast. ✓
- `maxKeyByteLength` parameter — `int`, bounded at 64 KB ≪ int.MaxValue. ✓

No int-vs-long bugs introduced by Parts 1+4. The cycle-10 r3 `OverflowException` class of bug (which motivated `SkyOmega.Bcl` long-indexed structures in 1.7.53) is structurally prevented by the existing long-indexed primitives.

### Validation

- 15 BBHash/Mphf tests green (including the two ADR-042 equivalence tests from 1.7.60).
- 546 Storage tests green.

## [1.7.60] - 2026-05-16

**Headline:** ADR-042 Parts 1 + 4 — first slice of MPHF construction memory adaptive sizing. The `BBHashBuilder.Build` algorithm now (1) iterates the level-0 input range [1..N] directly rather than materializing it into a `ChunkedList<long>` (saves 32 GB at N=4B atoms), and (2) accepts a Span-based `GetKeyDelegate` that fills a caller-owned scratch buffer instead of allocating a fresh `byte[]` per call (saves ~770 GB of GC churn across the multi-pass build at 4 B atoms). The remaining ADR-042 work — Part 2 (mmap-backed streaming translation) and Part 3 (re-hash second pass eliminating per-level `keyPositions`) — is queued for the next slice.

### Added

- **`GetKeyDelegate`** in `BBHashBuilder.cs`: `delegate ReadOnlySpan<byte> GetKeyDelegate(long inputIndex, Span<byte> scratch)`. The new key-access shape for high-volume MPHF construction.
- **`BBHashBuilder.Build(long, int, GetKeyDelegate, IObservabilityListener?)`** — Span-based overload taking a maximum key byte length so the builder can allocate one scratch buffer for the entire build. Used by the production path (`SortedAtomStoreExternalBuilder.BuildMphfFiles`).
- Two new validation tests in `BBHashTests.cs`:
  - `Build_SpanApi_ProducesIdenticalResultToFuncApi` — equivalence pin between the legacy Func-based path and the Span-based path on the same key set.
  - `Build_SpanApi_ScratchBufferReuseDoesNotCorruptHash` — defensive test that intentionally fills the scratch with garbage before each key copy, verifying the builder doesn't retain a span past a single call.

### Changed

- **`BBHashBuilder.Build`** internal structure: level 0 no longer materializes `remaining = new ChunkedList<long>` populated with [1..keyCount]. Instead, the level loop branches on `levelIdx == 0` and uses `(k + 1)` directly for input-index lookup; the `remaining` list is allocated lazily as the level-0 `bumped` set when entering level 1+. Branch is constant per level, perfectly predicted, zero per-iteration cost.
- **`BBHashBuilder.Build(long, Func<long, byte[]>, ...)`** is now a thin wrapper around the Span-based overload. Existing callers (tests, ad-hoc usage) continue to work unchanged; the wrapper copies the legacy byte[] into the scratch on each call. Behavior is byte-equivalent to the pre-1.7.60 implementation.
- **`SortedAtomStoreExternalBuilder.BuildMphfFiles`** switched to the Span-based `BBHashBuilder.Build` overload with `maxKeyByteLength: 4096`. Per call: `atoms.GetAtomSpan(sortedPos).CopyTo(scratch); return scratch.Slice(0, span.Length);` — no per-key allocation.

### Validation

- 14 BBHash tests green (12 pre-existing + 2 new explicit ADR-042 tests).
- 546 Storage tests green.
- Output byte-equivalence verified at test scale via the Func ⇄ Span equivalence test.

### What's queued for next ADR-042 slice

- Part 2 — Mmap-backed streaming `atoms.idx` translation (eliminates the 32 GB persistent `ChunkedArray<long>` translation).
- Part 3 — Re-hash second pass (eliminates the 32 GB-at-level-0-decaying `keyPositions` `ChunkedArray<long>`).
- Part 5 — `ProcessMemoryProbe` (shared with ADR-040) and host-adaptive validation.

After all four substrate parts ship, ADR-042 moves Accepted → Completed and the projected peak RSS drops from 100 GB at 4 B atoms to ~15 GB (BitVectors + `bumped` transient).

## [1.7.59] - 2026-05-16

**Headline:** Targeted N-Triples parser optimization. `NTriplesStreamParser.Peek()` was missing `[MethodImpl(MethodImplOptions.AggressiveInlining)]` — the same annotation `TurtleStreamParser.Peek()` has carried since 1.7.4. Adding it produced a measured **+6.0 % end-to-end / +7.4 % steady-state** improvement on 10M-triple bulk-load. The remaining ~25 % steady-state gap (Turtle 730K tps vs N-Triples 583K tps at Wikidata shape) is grammar-inherent: N-Triples reads ~6× more source bytes per triple than prefix-resolved Turtle.

### Changed

- **`NTriplesStreamParser.Peek()` and `PeekAhead()`** annotated with `[MethodImpl(MethodImplOptions.AggressiveInlining)]`. The hot path through `ParseIriRefSpan` (lines 319-396) calls `Peek` once per IRI byte — ~38 calls for a typical Wikidata IRI vs ~6 for the prefix-resolved Turtle equivalent. Inlining the bounds-check + array index eliminates per-call dispatch overhead.

### Validation

- 137 N-Triples-related tests in Mercury.Tests green.
- 10M-triple bulk-load comparison: avg 360,889 → 382,425 triples/sec (+6.0 %). Steady-state mid-run samples 543,394 → 583,548 tps (+7.4 %). Limits register entry [ntriples-parser-per-triple-perf](docs/limits/ntriples-parser-per-triple-perf.md) moves Latent → **Resolved-Partially**.

### Methodology note

The Tier 2 profile (intended via `dotnet-trace` + `cpu-sampling`) revealed that `cpu-sampling` is `collect-linux`-only; the `dotnet-sampled-thread-time` profile on macOS reports nearly 100 % `UNMANAGED_CODE_TIME` on I/O-mixed workloads because samples land on the kernel side of `read()` / `recv()`. Replacement methodology: **steady-state rate measurement** from the existing 100K-triple-interval `load.progress` JSONL records, plus **structural code-read comparison** with the Turtle parser's `Peek()` annotation. Combined evidence was sufficient to ship the bounded fix; deeper hot-method attribution (Apple Instruments.app / `xctrace`) is queued for future rounds if/when Options B (vectorized `IndexOfAny` IRI scan) or C (`ConsumeNonNewline` specialization) become candidates.

### References

- [N-Triples parser profile + decision (2026-05-16)](docs/validations/ntriples-parser-profile-2026-05-16.md) — full measurement + structural analysis.
- [ntriples-parser-per-triple-perf](docs/limits/ntriples-parser-per-triple-perf.md) — limits register entry, now Resolved-Partially.

## [1.7.58] - 2026-05-16

**Headline:** Ships ADR-041 cleanup-on-exception for bulk-tmp intermediates. The cycle-10 r3 incident pattern (BBHash `OverflowException` 2026-05-10 1.7.52, MPHF non-convergence 2026-05-11 1.7.54) left ~1.2 TB of intermediate chunk files orphaned after a Finalize-time exception, requiring manual `rm -rf` before retry. 1.7.58 closes this operationally: cleanup fires uniformly on both success and exception paths, with a `MERCURY_PRESERVE_BULK_TMP_ON_EXCEPTION=1` env var preserving the existing behavior for diagnostic sessions.

### Added

- **`BulkTmpCleanupEvent`** structured event emitted once per `MergeAndWrite` invocation. Includes `Trigger` ("merge_success" | "merge_exception" | "manual_rebuild"), `ChunksDeleted`, `ChunkBytesReclaimed`, `ElapsedDuration`, `AnyDeleteFailures`, and `FirstFailureMessage`. JSONL records emit under `phase: "bulk_tmp_cleanup"` for per-cycle attribution after the substrate becomes uniform across success and exception paths.
- **`MERCURY_PRESERVE_BULK_TMP_ON_EXCEPTION=1` env var.** When set, chunk files are preserved on merge-phase exception (forensic mode). Default behavior cleans unconditionally — matches the pre-1.7.58 success-path contract uniformly extended.
- Four new validation tests in `Mercury.Tests.Storage.SortedAtomStoreExternalBuilderTests`:
  - `BulkTmpCleanup_SuccessPath_EmitsMergeSuccessTrigger`
  - `BulkTmpCleanup_MergeException_CleansAndEmitsMergeExceptionTrigger`
  - `BulkTmpCleanup_PreserveFlagSet_KeepsChunksOnException`
  - `BulkTmpCleanup_NonBulkTmpPath_FailsAssertion`

### Changed

- **`MergeAndWrite` cleanup loop now asserts** that every chunk file path contains `bulk-tmp` as a directory segment. Fail-fast `InvalidOperationException` defends against a future refactor accidentally passing output paths (`atoms.atoms`, `atoms.offsets`, `atoms.mphf`, `atoms.idx`) into `chunkFiles`. Per ADR-041 Part 2.
- **Default tempDir conventions updated.** `BuildExternal` default tempDir is now `<TempPath>/bulk-tmp/sorted-atom-build-<guid>` (was `<TempPath>/sorted-atom-build-<guid>`). `SortedAtomBulkBuilder` default tempDir is now `<TempPath>/bulk-tmp/sorted-atom-bulk-<guid>` (was `<TempPath>/sorted-atom-bulk-<guid>`). Both now satisfy the segment assertion by construction without requiring callers to wire the convention.
- **`QuadStore.FinalizeSortedAtomBulkIfPresent` now wraps `bulkBuilder.Finalize()` and the EnumerateResolved replay loop in try/finally so `bulkBuilder.Dispose()` always runs.** This closes the cycle-10-r3 actual root cause: on `bulkBuilder.Finalize()` exception (BBHash failure), the `bulkBuilder.Dispose()` call lived on the success path. The Dispose cleans the SortedAtomBulkBuilder's `_tempDir` (including the resolveSorter's `bulk-tmp/sorted-vocab/assigned-ids-resolver/` subdirectory) — without it, the ~1.2 TB resolver-spill chunks were orphaned even though the `MergeAndWrite` internal finally cleaned its chunkFiles.

### Fixed

- **Cycle 10 r3 incident pattern fully closed.** The combination of `MergeAndWrite` cleanup-on-exception (already in finally; this release adds the `BulkTmpCleanupEvent` for visibility) + the new `BulkBuilder.Dispose()` guarantee in `QuadStore.FinalizeSortedAtomBulkIfPresent` means a Finalize-time exception (BBHash overflow, non-convergence, or any other post-merge failure) reclaims all bulk-tmp residue without operator intervention. The `mercury --rebuild-mphf` recovery path's "after rebuild, operator still has to clean manually" footgun is gone.

### Validation

- All 4 new ADR-041 cleanup tests green.
- 540 Storage tests green after rename of test tempDir paths to use `bulk-tmp` as a path segment (mechanical, matches the production convention).

### Documentation

- **WDBench aggregate distribution table shipped** ([docs/validations/wdbench-aggregate-distribution-2026-05-16.md](docs/validations/wdbench-aggregate-distribution-2026-05-16.md)) — publication-grade percentile synthesis across the complete 5-category × 2-substrate paired matrix (5,316 queries, 1.7.57 substrate generation). Headline: median 69 ms (full) / 62 ms (truthy); p99 ≈ 52 s; 52.2 % completion rate; **0 failed**. Closes the Tier 2 publication-prep deliverable.
- `externalsorter-fd-pool-bypass.md` limits doc retracted as a false alarm (code review confirmed the FD pool IS engaged on the trigram-drain path via `ExternalSorter.ChunkReader.RefillBuffer → BoundedFileStreamPool.Get`).

### References

- [ADR-041](docs/adrs/mercury/ADR-041-cleanup-on-finalize-exception.md) — moved Proposed → **Completed (2026-05-16)**.

## [1.7.57] - 2026-05-11

**Headline:** Closes the listener wire-through gap that made 1.7.56's MPHF instrumentation silently no-op for `--rebuild-mphf`. Audit pass over every `IObservabilityListener? listener = null` method confirms this was the only category-error gap. Adds a regression test that pins the contract.

### Fixed

- **`QuadStore.RebuildMphf` was ignoring its own `_observabilityListener` instance field.** The CLI sets `pool.Active.ObservabilityListener = jsonlListener` once at startup (Program.cs:364), but `pool.Active.RebuildMphf()` at line 520 was passing no listener, and `RebuildMphf(listener = null)` did NOT fall back to the instance field — silently passing null down the chain. Result: zero MPHF events emitted during `--rebuild-mphf` despite the 1.7.56 instrumentation being correctly plumbed through `BBHashBuilder` and `BuildMphfFiles`. Two-part fix:
  - `QuadStore.RebuildMphf` now uses `listener ?? _observabilityListener` so the instance-set listener is honored when no explicit listener is supplied (matches the pattern at SortedAtomBulkBuilder construction).
  - `Program.cs:520` passes `jsonlListener` explicitly (belt-and-suspenders — clearer to future readers, robust against future API refactors).

### Added

- **Regression test** `RebuildMphf_NoExplicitListener_UsesInstanceObservabilityListener` (`tests/Mercury.Tests/Storage/SortedAtomStoreCliPlumbingTests.cs`). Builds a small Reference store, deletes `atoms.mphf` + `atoms.idx` to simulate the post-crash recovery scenario, reopens, sets the listener as an instance property, calls `RebuildMphf()` WITHOUT a listener argument, and asserts the listener receives `MphfBuildStartedEvent` + `MphfLevelCompletedEvent` + `MphfBuildCompletedEvent`. Pins the contract so a future refactor can't reintroduce the silent no-op.

### Audit

Exhaustive pass over every method accepting `IObservabilityListener? listener = null` confirms `QuadStore.RebuildMphf` was the only critical gap:

| Method | Caller | Listener flow | Status |
|---|---|---|---|
| `SortedAtomBulkBuilder` ctor | `QuadStore.cs:669` | `listener: ObservabilityListener` instance | ✅ |
| `MergeAndWrite` | `SortedAtomBulkBuilder.cs:391` | `_listener` field | ✅ |
| `MergeAndWrite` | `BuildExternal` (line 175) | NONE — non-production (tests only) | ⚠️ documented |
| `RebuildMphfFromSealedStore` | `QuadStore.cs:1226` | passes through param (gap was upstream) | ✅ |
| `QuadStore.RebuildMphf` | **`Program.cs:520`** | **was: ignored instance, now: falls back to it** | ✅ FIXED |
| `BBHashBuilder.Build` | `BuildMphfFiles` (line 686) | YES (1.7.56 wiring) | ✅ |

### Background

The 2026-05-11 cycle 10 Phase 3 incident: 1.7.56 added MPHF instrumentation to `BBHashBuilder` + `BuildMphfFiles`, but the `--rebuild-mphf` CLI entry point silently dropped the listener at `QuadStore.RebuildMphf`. The recovery run (after the deploy-during-running-process crash) consumed 48 minutes producing only state records (gc/loh/rss/disk_free) with zero MPHF-specific events. The 1.7.56 instrumentation surface was correct; the wire-through gap was at the CLI/QuadStore boundary. This release closes it and audits the broader pattern.

### Validation

- 4402 Mercury.Tests pass (was 4401; +1 regression test).
- Full solution builds clean with no warnings.
- Global tool installed at 1.7.57.

---

## [1.7.56] - 2026-05-11

**Headline:** MPHF construction instrumented end-to-end. ADR-039 attribution gap surfaced mid-flight by cycle 10 Phase 3 — the substrate had zero MPHF-specific metric emission, so per-level convergence, dense-fallback engagement, and per-level wall-clock were invisible. Four new JSONL event records close the gap. The in-flight cycle 10 Phase 3 process (loaded with 1.7.55) keeps its mapped binary, so 1.7.56's value materializes for `mercury --rebuild-mphf` post-cycle re-runs and all subsequent MPHF construction.

### Added

- **MPHF event surface in `IObservabilityListener`** (`src/Mercury.Abstractions/MphfMetrics.cs`, `IObservabilityListener.cs`). Four new event structs + listener methods:
  - `MphfBuildStartedEvent` — atom count, γ, MaxLevels, MaxDenseKeys, base seed.
  - `MphfLevelCompletedEvent` — per-level convergence: index, remaining at entry, bit count, placed, bumped, level duration. Closes the per-level opacity gap.
  - `MphfDenseFallbackEvent` — fires only when the iterative phase leaves keys un-placed; carries dense key count + levels used.
  - `MphfBuildCompletedEvent` — atom count, level count, dense count, file sizes, build + total durations.
- **JsonlMetricsListener handlers** for all four events (`src/Mercury/Diagnostics/JsonlMetricsListener.cs`). Each emits as a `phase=mphf_*` JSONL record with `record_kind=event`. `mphf_level` records carry a precomputed `placement_ratio` (`placed / remaining_at_entry`) — expected ≈ 1 − e^(−1/γ) ≈ 0.63 at γ=2.0; meaningful drift indicates hash-distribution problems on the input set.
- **`BBHashBuilder.Build` accepts an optional `IObservabilityListener`** (`src/Mercury/Storage/Mphf/BBHashBuilder.cs`). Per-level Stopwatch + listener callbacks at level completion + dense engagement. Default null preserves the original signature; existing call sites and tests need no changes.
- **`SortedAtomStoreExternalBuilder.BuildMphfFiles` threads the listener through** to the builder and emits the completed event with on-disk file sizes after writing `atoms.mphf` and `atoms.idx`. The existing stderr `[mphf]` summary line is kept for human-tail visibility; structured events go to JSONL.
- **Two new BBHash listener tests** (`tests/Mercury.Tests/Storage/Mphf/BBHashTests.cs`):
  - `Build_WithListener_EmitsStartLevelAndCompleteEvents` — confirms start + per-level events fire with correct shape (remaining strictly decreases, placed + bumped == remaining at each level).
  - `Build_WithListener_DenseFallback_EmitsDenseFallbackEvent` — confirms dense-fallback event fires when forced via low `MaxLevels`.

### Background

The cycle 10 plan attributes per-fix wins via cycle 9 baseline + ~55 min MPHF − any B1/B2/B3 wins. Without MPHF-specific timing, that "+~55 min" assumption was unfalsifiable from this run alone — total rebuild wall-clock alone would aggregate MPHF construction over secondary-index construction with no causal evidence. The gap surfaced when grepping the in-flight bulk JSONL for MPHF events returned zero hits: 1.7.55 had zero structured MPHF emission anywhere in `BBHashBuilder`, `BBHash`, or `MphfTranslationTable`. A previous TODO in `BuildMphfFiles` ("add a structured event in a follow-up if cycle 10 results warrant") deferred the work; cycle 10 results warrant.

### Validation

- 12 Mercury.Tests BBHash tests pass (was 10; +2 new listener-event tests).
- Full solution builds clean with no warnings.
- Global tool installed at 1.7.56; running cycle 10 Phase 3 process unaffected (binary loaded at process start, file overwrite doesn't reach loaded image).
- Post-cycle `mercury --store wiki-21b-ref-r3 --rebuild-mphf --no-repl --metrics-out <file>` will produce the full per-level breakdown against the production 21.3 B sealed atom store; in-flight cycle 10 Phase 3 retains the coarse `[mphf]` stderr signal (total wall-clock + level count) for cross-check.

---

## [1.7.55] - 2026-05-11

**Headline:** BBHash MPHF construction made deterministic at any N via dense final-level fallback + `MaxLevels` 24→40. Surfaced by cycle 10 Phase 3 second failure (2 keys still bumped after 24 iterative levels). Adds `mercury --rebuild-mphf` recovery surface so a 12-hour parser+merge investment isn't lost to MPHF-only failures. Plus ADR-040 / ADR-041 for the substrate-discipline follow-ups (Proposed).

### Fixed

- **`BBHashBuilder` non-convergence at production scale.** At γ=2.0, expected levels for N=4 × 10⁹ ≈ 23.7 — the prior `MaxLevels=24` sat at the *expected* value, not the worst case, so ~50 % of runs would land over the threshold. Cycle 10 Phase 3 (2026-05-10) reached parser-end + merge-end (atoms.atoms 99 GB byte-identical to cycle 9) only to fail in `BuildMphfFiles` with `"2 keys still bumped after 24 levels"`. Substrate documentation flagged the risk and deferred the fix — the deferral cost 12 hours of recoverable work.
- Two-part structural correction:
  - `MaxLevels` 24 → 40 (defense-in-depth: probability of needing 40+ levels at any reasonable N is effectively zero).
  - **Dense final-level fallback** per the BBHash paper. Any keys still un-placed after the iterative phase are stored in `BBHash.DenseKeys` (a flat `byte[][]` set, bounded by `MaxDenseKeys = 1024`). `Lookup` chains: iterative levels → dense linear-scan (exact byte compare, no false positives) → -1 (definitively not in set). Convergence is now deterministic at any N — the substrate's own predicted "pathological seed" failure mode is structurally closed.

### Added

- **`mercury --rebuild-mphf` CLI subcommand** (`src/Mercury.Cli/Program.cs`). Opens an existing sealed `SortedAtomStore` and reruns `BuildMphfFiles` standalone. Saves the 12+ hours of parser + merge work that would otherwise be re-done after an MPHF-only failure. Recovery flow: kill failed bulk-load → `mercury --store X --rebuild-mphf --no-repl` → MPHF + idx written → `mercury --store X --rebuild-indexes --no-repl` → Phase B complete.
- **`QuadStore.RebuildMphf(IObservabilityListener?)`** (`src/Mercury/Storage/QuadStore.cs`). Public method that delegates to a new `internal static SortedAtomStoreExternalBuilder.RebuildMphfFromSealedStore`. Asserts SortedAtomStore-backed (Reference profile); throws clearly for Hash-backed stores.
- **`BBHash` file format Version 2.** Adds `[u64 dense_offset][u32 dense_count][per dense key: u32 length + bytes]` tail after the iterative level data. Version 1 readers explicitly rejected (v1 files never reached production — the 1.7.52 v1 codepath only crashed before any v1 MPHF file persisted).
- **Three new BBHash tests** (`tests/Mercury.Tests/Storage/Mphf/BBHashTests.cs`):
  - `Build_DenseFinalLevel_HandlesUnconvergedKeys` — forces dense path via `MaxLevels=4`, validates correctness + uniqueness.
  - `Build_DenseFallback_RoundTripsThroughSerialization` — write/read round-trip preserves dense keys + lookup behavior.
  - `Build_DenseFallback_ExceedsMaxDenseKeys_ThrowsWithDiagnostic` — fail-fast when dense set overflows `MaxDenseKeys`.
- **ADR-040 — Readahead Memory Adaptive Sizing** (Proposed). Substrate-adaptive readahead budget at MergeAndWrite start; lazy back-buffer allocation; eager teardown on chunk exhaustion; `ReadAheadBudgetEvent` + `ReadAheadFootprintSampleEvent` observability; `ProcessMemoryProbe.AvailablePhysicalBytes()` via P/Invoke. Implementation deferred to cycle 11.
- **ADR-041 — Cleanup-on-Exception for Bulk-Tmp Intermediates** (Proposed). Try/finally around bulk-tmp consumers in `MergeAndWrite` so cleanup fires on both success and exception paths. Resolves the 1.2 TB orphaning observed in both cycle 10 Phase 3 failures (1.7.52, 1.7.54). `MERCURY_PRESERVE_BULK_TMP_ON_EXCEPTION=1` opt-out for diagnostic sessions. Implementation deferred to cycle 11.

### Validation

- 4399 Mercury.Tests pass (was 4396; +3 new dense-fallback tests).
- 12 SkyOmega.Bcl.Tests pass.
- Cycle 10 Phase 3 recovery: planned via `mercury --rebuild-mphf wiki-21b-ref-r3` against the existing 99 GB sealed atoms — runs MPHF construction only, expected ~15-30 min vs the 12+ hours that would be required to restart from latest-all.ttl.bz2.

### Notes

- The substrate's own predicted convergence-boundary risk in `BBHashBuilder.cs:23-28` (pre-1.7.55) is now structurally resolved. The deferred-debt pattern — flagging a risk but not building the structural mitigation — cost a 12-hour production run. Lesson documented in the Phase 3 retrospective.
- File-format Version bumped 1→2. The v1 path shipped in 1.7.52 / 1.7.53 / 1.7.54 but never produced a persisted MPHF file at production scale (all three failed before writing). v1 readers are not required.

---

## [1.7.54] - 2026-05-10

**Headline:** Fix B2 readahead concurrency-contract violation surfaced by external review during cycle 10 Phase 3. `ChunkReadAheadDispatcher` was sharing `BoundedFileStreamPool` across N workers in violation of the pool's single-threaded contract. Phase 3 run killed at ~28 % parser before merge could exercise the racy path; substrate corrected before resuming.

### Fixed

- **`ChunkReadAheadDispatcher` worker-local short-lived FileStreams** (`src/Mercury/Storage/ChunkReadAheadDispatcher.cs`). Workers now open `using var fs = new FileStream(req.Path, ...)` per refill instead of calling `_pool.Get(req.Path)`. `FillBack` already seeks to its tracked `_filePosition` (`ChunkReadAheadBuffer.cs:148`), so a fresh stream per refill is always at the correct offset. Per-refill `open() + seek() ≈ 12 µs`, negligible against the ~10 ms cold / ~0.3 ms cached 4 MB-buffer read. FD pressure unchanged (peak ≈ `poolSize + workerCount` ≈ 64 + 8 = 72).
- **Constructor signature change**: `ChunkReadAheadDispatcher(BoundedFileStreamPool pool, int? workerCount)` → `ChunkReadAheadDispatcher(int streamBufferSize, int? workerCount)`. Caller in `SortedAtomStoreExternalBuilder` passes `MergeFileStreamBufferSize` (8 KB).

### Added

- **`BoundedFileStreamPool` thread-affinity contract guard** (`src/Mercury/Storage/BoundedFileStreamPool.cs`). First `Get`/`Drop` claims `_ownerThreadId` via `Interlocked.CompareExchange`; any subsequent call from a different managed-thread-id throws `InvalidOperationException` naming the violator. Cost: one volatile read + int compare per call after the first. Catches the failure mode at first cross-thread access rather than at runtime corruption.
- **`BoundedFileStreamPoolTests.Get_CrossThreadAccess_ThrowsContractViolation`** — regression guard for the contract.
- **`docs/limits/readahead-pool-concurrency-contract.md`** — limits-register entry capturing this contract violation as a *resolved* substrate concern. Sister entry to `collection-element-count.md` and `runtime-fd-detection.md` — same family of "documented contract that the type system cannot enforce; needs a runtime guard at the abstraction boundary."

### Notes

- Reviewer's short-term workaround (`MERCURY_MERGE_READAHEAD=0`) was rejected per substrate-discipline call ("no shortcuts"). Structural fix shipped instead.
- Phase 3 attribution rerun against 1.7.54: B1 + B2 + B3 + ADR-037 + cleanup hook all measured cleanly. The B2 attribution is preserved (not deferred) because the fix preserves B2's architectural intent (per-chunk frontier readahead) while removing the unsafe shared mutation.

---

## [1.7.53] - 2026-05-10

**Headline:** New `SkyOmega.Bcl` project (substrate-level BCL extensions) + `BBHashBuilder` int32-overflow fix surfaced by cycle 10 Phase 3 production-run crash at ~4 B atoms. Phase 3 unblocked.

### Added

- **`SkyOmega.Bcl` project** (`src/SkyOmega.Bcl/`). Substrate-level home for BCL extensions Sky Omega needs but cannot NuGet-ify due to the substrate-independence discipline. Mercury now references it; future migrations queued for `BZip2*` decompression streams and `Varint` encoding helpers.
- **`ChunkedList<T>`** and **`ChunkedArray<T>`** (`src/SkyOmega.Bcl/Collections/`). Long-indexed, chunked storage (default 1 M elements per chunk) supporting > `int.MaxValue` element collections. No doubling-on-growth element copy (only the top-level pointer array doubles). 12 unit tests covering basic round-trip, chunk-boundary crossings, and indexing past the int32 limit.
- **`BitVector`** relocated from `SkyOmega.Mercury.Storage.Mphf` → `SkyOmega.Bcl.DataStructures` (already long-indexed, qualifies as substrate-level BCL extension).
- **`SplitMix64Hash`** in `SkyOmega.Bcl.Hashing` (relocated and renamed from `SkyOmega.Mercury.Storage.Mphf.MphfHash`). Same algorithm, broader home.
- **`docs/limits/collection-element-count.md`** — limits-register entry capturing the int32-cap class as a *resolved* substrate-level concern. Sister entry to `runtime-fd-detection.md` and `bulk-load-memory-pressure.md` — same family of "hard OS/BCL ceiling that the application surface obscures."

### Fixed

- **`BBHashBuilder` int32 overflow at production scale** (`src/Mercury/Storage/Mphf/BBHashBuilder.cs`). Cycle 10 Phase 3 21.3 B production run on 1.7.52 crashed during MPHF construction at chunk-004045 (~4 B atoms) with `OverflowException` from `new List<long>(checked((int)keyCount))`. Five distinct int32 traps in one method:
  - `new List<long>(checked((int)keyCount))` — capacity arg
  - `new long[keyCount]` translation array — int32 element cap
  - `new Dictionary<long,int>(remaining.Count)` — capacity + bucket count
  - `new long[remaining.Count]` keyPositions — same
  - `new List<long>()` bumped collector — hits cap on next bump past 2.15 B
- Rewrite uses `ChunkedList<long>` for `remaining` / `bumped`, `ChunkedArray<long>` for `translation` / `keyPositions`, and a **bit-vector pair (seen + collided)** in place of the `Dictionary<long,int>` collision counter. Bit-vector pair is bounded by `~bitCount × 2 / 8` bytes — at 4 B atoms × γ=2.0 = ~2 GB per level vs the `Dictionary<long,int>`'s estimated > 96 GB at the same scale (which would have OOM'd before reaching the int32 trap). All loop counters widened to `long`.
- `BBHashBuilder.BuildResult.Translation` signature changed `long[]` → `ChunkedArray<long>`. `MphfTranslationTable.WriteTo` signature updated correspondingly. All callers and tests updated.

### Validated

- All 4395 Mercury.Tests pass (37 BBHash/MPHF/SortedAtomStore-specific).
- All 12 SkyOmega.Bcl.Tests pass.
- Phase 3 production restart unblocked: same substrate, same algorithms, same lookup semantics; only the construction-time data structures changed.

### Notes

- This fix triggered the **collection-element-count** limits-register entry. Per `feedback_resource_limit_class_audit`, the discipline is: *every* interaction with an int32-bounded BCL collection where the count is input-derived must use the chunked equivalents. The substrate forbids "safe-N" thinking.

---

## Cycle 9 — 21.3 B Production Validation (2026-05-09)

Not a release tag, but a substantive validation milestone. Substrate `wiki-21b-ref-r2` (since deleted to free disk for cycle 10) loaded full Wikidata 21.3 B Reference + Sorted on **1.7.50** in **35 h 35 m wall-clock** (vs cycle 8's 46 h with intervention).

### Validated

- **ADR-037 → Completed.** `parser_blocked_on_spill_ms = 78.9` across 9 h 18 m parser wall-clock = **0.000236 % blocked** vs cycle 8's projected ~5 h (38 %) at sequential. Parser wall-clock 14 h 15 m → 9 h 18 m = **−4 h 57 m measured saving at 21.3 B**, matching the falsifiable hypothesis stated by [ADR-037](docs/adrs/mercury/ADR-037-pipelined-spill-bulk-builder.md). Limit [`spill-blocks-parser.md`](docs/limits/spill-blocks-parser.md) Resolved at production scale.
- **1.7.49 cleanup hook → production-validated.** `chunks_deleted: 3,923`, `chunk_bytes_reclaimed: 3,955,458,913,128 bytes` (~3.96 TB) at end-of-merge instead of end-of-run. Manual `rm -rf` intervention requirement (cycle 8) eliminated structurally. Limit [`intermediate-cleanup-deferred-to-run-end.md`](docs/limits/intermediate-cleanup-deferred-to-run-end.md) Resolved at production scale.
- **Substrate identity preserved.** Cycle 9 produced byte-identical indices to cycle 8: atoms.atoms 99 GB, atoms.offsets 30 GB, gspo.tdb 1.0 TB, gpos.tdb 1.0 TB, trigram.posts 4.6 GB, total ~2.13 TB; 4,005,235,528 atoms; 17,029,283,265 GPOS entries; 7,472,855,623 trigram entries. Pipelined-spill + cleanup-hook changes were correctness-preserving.

### WDBench cold baseline against `wiki-21b-ref-r2`

1,199 queries (660 paths + 539 c2rpqs), per-query timeout 60 s, comparable to cycle 8's 2026-04-29 baseline:

- **588 completed (vs cycle 8's 544)** — 44 hard queries that timed out in cycle 8 completed under 60 s in cycle 9.
- **10 h 44 m total wall-clock (vs cycle 8's 11 h 30 m)** — 46 min faster (~7 %), driven by the 44 fewer timeouts × ~60 s each.
- Aggregated completed-only percentiles: p25 2.69 ms, p50 65 ms, p75 966 ms, p90 8.68 s, p95 23.13 s, p99 48.24 s, max 58.57 s. p50 +44 % vs cycle 8 is *composition shift* (44 newly-completed slow queries pull median up); p75–p99 all dropped 23–32 %.
- 0 query failures, 0 parser failures across 1,199 queries on 1.7.50 — cancellation contract (1.7.46) and property-path grammar (1.7.47) stable at production scale.

### Cumulative optimization story (Phase 6 → Cycle 9)

| Cycle pair | Wall-clock | Optimization shapes (see [feedback_optimization_taxonomy](.claude/projects/-Users-bemafred-src-repos-sky-omega/memory/feedback_optimization_taxonomy.md)) |
|---|---:|---|
| Phase 6 → Cycle 8 | 85 h → 46 h, **−39 h** | Algorithmic (Hash → Sorted atom store, ADR-034), avoiding-work (prefix compression on output, FD pool), correctness-class fixes |
| Cycle 8 → Cycle 9 | 46 h → 35 h 35 m, **−10 h 25 m** | Architectural (ADR-037 pipelined spill, −4 h 57 m measured), avoiding-work (1.7.49 cleanup hook, ~5 h avoided intervention) |
| **Phase 6 → Cycle 9 (cumulative)** | **85 h → 35 h 35 m, −58.1 %** | All measured-vs-measured per [feedback_no_projection_baselines](.claude/projects/-Users-bemafred-src-repos-sky-omega/memory/feedback_no_projection_baselines.md) |

Validation doc: [docs/validations/adr-037-cycle9-21b-2026-05-09.md](docs/validations/adr-037-cycle9-21b-2026-05-09.md). Mercury observation: `urn:sky-omega:incident:cycle9-21b-complete-2026-05-08`.

---

## [1.7.50] - 2026-05-06

**Headline:** [ADR-037](docs/adrs/mercury/ADR-037-pipelined-spill-bulk-builder.md) pipelined spill in `SortedAtomBulkBuilder`. 100 M Wikidata Reference + Sorted gradient: parser-blocked-on-spill drops from 95 s (33 % of parser wall-clock) to **0.44 ms (~0 %)** — a 216,000× reduction on the load-bearing metric. End-to-end wall-clock −25.6 % (285 s → 212 s). Queue depth steady-state 0 across all 18 handoffs (bound-1 sufficient). Merge phase unchanged within ±5 %.

### Added

- **`SortedAtomBulkBuilder` pipelined-spill architecture** (`src/Mercury/Storage/SortedAtomBulkBuilder.cs`). Single background worker thread drains a `BlockingCollection<SpillJob>` at `BoundedCapacity = 1`. Parser snapshots the full buffer, swaps in a fresh List, hands the snapshot to the worker via `Add` — after which the parser never touches the snapshot. Worker exclusively owns its in-flight buffer; runs sort + write on a separate core; accumulates output paths in `_workerChunkFiles`; merges those into the parser-owned `_chunkFiles` at `Finalize`. With cycle 8's parser-fill ~13 s/chunk vs sort+write ~7–8 s/chunk, queue depth stays at 0 — the parser never blocks, exactly the falsifiable hypothesis ADR-037 stated.
- **Worker-fault propagation via `CancellationTokenSource`** (Decision 4). Worker captures any sort/write/listener exception in `_workerException`, then cancels `_faultCts`. Parser's `Add(item, _faultCts.Token)` unblocks via `OperationCanceledException`; the catch path calls `ThrowIfWorkerFaulted` which throws `InvalidOperationException` with the original exception as `InnerException`. *Initial draft used `CompleteAdding` from the worker; that races with concurrent parser `Add` and throws `InvalidOperationException("CompleteAdding may not be used concurrently with additions to the collection")`* — caught immediately by the worker-exception unit test. Race fix recorded in Mercury as `pattern:cancellation-not-completeadding-for-fault-wake`.
- **`ThrowIfWorkerFaulted` on every `AddOneAtomOccurrence`** (Decision 4). The check is the load-bearing concurrency-correctness bit — a silent loss of a sort/write exception would corrupt the resulting store. Surfaced on the parser's stack with the worker's exception chained, never lost.
- **`Dispose` shutdown contract for cancellation paths** (Decision 5). When the bulk builder is disposed without `Finalize`, `Dispose` calls `CompleteAdding` on the queue (safe because Dispose runs on the parser/owner thread, never concurrently with Add) and waits up to 30 s for the worker to drain. Verified in unit test `PipelinedSpill_DisposeWithoutFinalize_CompletesPromptly` (in practice well under 1 s).
- **`SpillEvent.QueueDepthAtHandoff`** field (`src/Mercury.Abstractions/SortedAtomMetrics.cs`). Captured by the parser immediately before `_spillQueue.Add` — the load-bearing measurement for tuning the bound. Steady-state 0 → bound-1 is sufficient and parser is never blocked. Cycle 9 will tell whether 21.3 B-scale composition holds the same.
- **`BulkBuilderCompletedEvent`** (`src/Mercury.Abstractions/SortedAtomMetrics.cs`). One-shot end-of-bulk-builder summary emitted at `Finalize`, just before `MergeAndWrite` begins. Carries `TripleCount`, `AtomOccurrenceCount`, `SpillCount`, `ParserBlockedOnSpill` (cumulative wall-time across all `Add` calls), `TotalParserWallClock` (start of first `AddTriple` to start of `MergeAndWrite`). With pipelining successful, `ParserBlockedOnSpill` drops to ≈ 0 vs the sequential version where it equaled `Σ(SortDuration + WriteDuration)`.
- **`IObservabilityListener.OnBulkBuilderCompleted`** (default no-op). The interface contract docstring now states explicitly that `OnSpill` fires from the worker thread while other bulk methods fire from the parser thread — ADR-037 Decision 6. `JsonlMetricsListener` is thread-safe via its existing internal bounded channel.
- **`docs/validations/adr-037-pipelined-spill-gradient-2026-05-06.md`** — A/B at 1 M / 10 M / 100 M against the 1.7.49 baseline. Headline numbers, queue-depth distribution (`{0: 18}` at 100 M), per-spill cost A/B (sort total +43 %, write total +60 % under pipelining — explained as expected: per-spill cost rises slightly under cross-thread contention but is hidden behind parser-fill, so net wall-clock drops), memory cost (~2.5× working set from holding the worker's snapshot concurrent with the parser's accumulator).
- **Three pipelined-spill unit tests** (`tests/Mercury.Tests/Storage/SortedAtomBulkBuilderTests.cs`):
  - `PipelinedSpill_QueueSaturation_ParserBlocksAndProducesCorrectStore` — 50 ms-delayed listener forces the worker behind; asserts `parser_blocked > 0` and store correctness.
  - `PipelinedSpill_WorkerException_SurfacesOnParserThread` — injected fault on the 2nd `OnSpill`; asserts the original surfaces on the parser stack with `InnerException` chain intact. Regression guard for the `CompleteAdding`-race fix.
  - `PipelinedSpill_DisposeWithoutFinalize_CompletesPromptly` — disposes mid-load; asserts shutdown < 30 s budget (in practice well under 1 s).

### Documented

- **[`docs/limits/spill-blocks-parser.md`](docs/limits/spill-blocks-parser.md) Triggered → Resolved (gradient validated, 21.3 B pending).** ADR-037 closes the cycle 8-projected ~5 h parser wall-clock reduction at gradient scale; cycle 9 closes the production claim.
- **[`docs/limits/bz2-decompression-single-threaded.md`](docs/limits/bz2-decompression-single-threaded.md) — 2026-05-06 wiring experiment recorded.** After 1.7.50 landed, parser consumption rose to ~31 MB/s at 100 M — close to the 33 MB/s single-threaded bz2 ceiling. Hypothesis: wire `ParallelBZip2DecompressorStream` (workerCount=4) into `LoadFileAsync`'s bulk-load path to restore producer-side headroom. **Measured:** all four metrics regressed (end-to-end +11 % slower, parser_blocked 25,000× worse, merge phase +54 %, RSS 7.5×). Reverted before shipping. Likely cause: thread + memory-bandwidth contention with the spill worker; parallel decoder's output side appears un-back-pressured. Recorded in Mercury as `pattern:component-vs-system-optimization` — isolated-component speedups (ADR-036 Phase 2's clean 2.62× bz2 measurement) are not predictive of system-level effect when components share scarce host resources.

### Behavioral discipline (memory + Mercury)

- **`feedback_gradient_scope.md`** — gradient validates performance changes; correctness/disk-pressure/observability changes need unit test + production-scale validation, not gradient theatre. Caught 2026-05-06 after running the gradient on a `File.Delete`-in-finally cleanup hook with no perf signal to detect.
- Mercury observation `obs:adr037-pipelined-spill-shipped-2026-05-06`: 100 M gradient confirms the hypothesis (`teaches pattern:cancellation-not-completeadding-for-fault-wake`).
- Mercury observation `obs:parallel-bz2-bulk-load-regresses-2026-05-06` + `pattern:component-vs-system-optimization`: end-to-end measurement at composition scale is the load-bearing protocol.

---

## [1.7.49] - 2026-05-06

**Headline:** Round 2 #2 — phase-transition cleanup hook in `SortedAtomStoreExternalBuilder.MergeAndWrite`. Cycle 8 surfaced that consumed occurrence chunks were held until run end (3.6 TB at 21.3 B), putting the GSPO drain phase within ~600 GB of `MinimumFreeDiskSpace` abort on a 7.3 TB host. Smaller hosts would have aborted mid-flight. Fix: delete chunk files in the merge `finally` block, immediately after readers Dispose. `MergeCompletedEvent` extended with `ChunksDeleted` + `ChunkBytesReclaimed` for cycle 9+ observability.

### Added

- **Phase-transition cleanup hook** (`src/Mercury/Storage/SortedAtomStoreExternalBuilder.cs`, `MergeAndWrite` finally block). After the merge loop completes and readers Dispose (each reader's Dispose calls `_pool.Drop(_path)` which closes the underlying FD), the chunk files are `File.Delete`'d. Best-effort try/catch — the caller's tempDir cleanup catches any stragglers. Releases disk pressure immediately at end-of-merge instead of waiting for end-of-run.
- **`MergeCompletedEvent.ChunksDeleted` + `ChunkBytesReclaimed`** (`src/Mercury.Abstractions/SortedAtomMetrics.cs`) — the cleanup is observable from JSONL without re-running with extra logging. JSONL emits `chunks_deleted` and `chunk_bytes_reclaimed` fields on `merge_completed` events.
- **Unit test `MergeAndWrite_DeletesConsumedChunks_AndReportsCounts`** (`tests/Mercury.Tests/Storage/SortedAtomStoreExternalBuilderTests.cs`) — uses a `CapturingMergeListener` to verify that `ChunkCount == ChunksDeleted` post-merge AND that the `occurrences/` filesystem directory is empty.
- **`docs/validations/intermediate-cleanup-gradient-2026-05-06.md`** — 1 M / 10 M / 100 M JSONL artefacts confirming counter wiring. Reframed as smoke + observability check, not perf gradient (the change is a `File.Delete` loop in a `finally`, off the hot path; running the gradient was over-scoped for the change class — surfaced the `feedback_gradient_scope` discipline).

### Documented

- **[`docs/limits/intermediate-cleanup-deferred-to-run-end.md`](docs/limits/intermediate-cleanup-deferred-to-run-end.md) Triggered → Resolved (in-flight; production validation = cycle 9).**

---

## [1.7.48] - 2026-05-06

**Headline:** First successful 21.3 B Reference + Sorted bulk-load **and** rebuild — substrate `wiki-21b-ref-r1` complete and verifiably queryable. ADR-034 Phase 1 closed at full Wikidata scale. Total wall-clock 46 h with intervention; ~32 h projected on a clean run with all fixes in place — **2.0× faster than Phase 6 baseline (85 h v1, retired)**.

### Added

- **`BoundedFileStreamPool`** (`src/Mercury/Storage/BoundedFileStreamPool.cs`) — bounded LRU cache of FileStream handles for the k-way merge phase. Replaces the prior architecture of "one FileStream per chunk reader, all open simultaneously" which hit the macOS launchd-applied ~10,240 FD soft limit at 21.3 B Wikidata scale (cycles 1, 4 crashed at chunk-010131 with EMFILE). Pool sized auto to `chunkCount` capped at `MergeFileStreamPoolHardCap` (8 K — chosen below macOS ~10 K effective limit, plenty of headroom for stdlib FDs). Below cap → 100% hit rate, zero evictions. Above cap → LRU eviction at the cap, completes cleanly with miss overhead. Wired into both merge paths: `SortedAtomStoreExternalBuilder.MergeAndWrite` (`b2d4e97`, `97d6ad6`) and `ExternalSorter<T>.Merge` (`dddfda3`). Cap lowered 32K → 8K in `880bfe1` after cycle 8 trigram drain crashed with the higher cap.
- **Profile-derived AtomStore dispatch** (`e8fa14f`). `StoreSchema.ForProfile(Reference)` now returns schema with `AtomStore = Sorted`; the prior code defaulted to Hash via the record-ctor default and required `--atom-store Sorted` flag to override. Cycles 1-3 silently used HashAtomStore for `--profile Reference` because the launch command dropped that flag. The `--atom-store` CLI flag is REMOVED entirely; profile is the single source of truth. Illegal combinations (Reference+Hash, Cognitive+Sorted) are unrepresentable.
- **Auto-pool-size the merge pool** (`97d6ad6`). Pool sized to `chunkFiles.Count` (zero evictions when chunks fit). Replaces fixed 64-stream cap which would have caused ~5h of miss overhead at 21.3B's 720-13K chunks. Cycle 8 atom-merge with 3,923 chunks: pool=3,923, peak_open=3,923, hits=63,949,590,286, misses=3,923 (one per chunk on initial open), **hit_rate=1.000000**.
- **Default chunk size 256 MB → 1 GB** (`4b7663c`). At 21.3 B: 17 K chunks → 4 K chunks. Single source of truth via `SortedAtomBulkBuilder.DefaultChunkBufferBytes = SortedAtomStoreExternalBuilder.DefaultChunkSizeBytes` constant reference (`07102cb`). The first attempt (`4b7663c`) only changed one of two duplicate constants — caught when cycle 5 chunk-rate matched cycle 4 exactly, fix in `07102cb` unifies them.
- **Bulk-load merge instrumentation infrastructure** (`c79e590`). Five new event types in `SkyOmega.Mercury.Abstractions`:
  - `RunConfigurationEvent` — one-shot at start of bulk-load. Discloses every load-bearing tuning + dispatch decision (profile, atomstore impl, chunk size, pool cap, resolver chunk size, disk-backed assigned ids, user pool override). Catches dispatch bugs in the second the run begins, not at the end.
  - `MergePoolState` — periodic state. Defined for future use by a periodic state producer.
  - `SpillEvent` — per-chunk spill in `SortedAtomBulkBuilder`. Carries chunk index, record count, bytes written, sort duration, write duration. Directly measures the parser-blocking spill cost rather than projecting it.
  - `MergeProgressEvent` — periodic mid-merge progress. Emitted every `MergeProgressEmissionInterval` (100 M) records during `MergeAndWrite`. Carries records_processed, atoms_emitted, resolver_records, pool stats, data_bytes_written. Closes the merge opacity gap surfaced by the cycle 6 21.3 B run (8+ h of unobservable merge progress).
  - `MergeCompletedEvent` — one-shot end-of-merge with full pool stats and totals. Replaces the ad-hoc `Console.WriteLine "[merge-pool]"` line with structured JSONL emission.
- **`docs/architecture/technical/bulk-load-flow.md`** — end-to-end ingest flow map (Reference profile, Sorted-backed). Eight stages from `.ttl.bz2` source to sealed Reference store with measured wall-clock numbers per phase. The structural map we hold visible while we work — every limits-register entry, every optimization, every "where is the wall-clock cost living" question lands somewhere on this diagram.
- **`docs/architecture/technical/observability-coverage.md`** — observability discipline. Inventories observable surfaces (Phase 7a parser/rebuild/process state) vs gaps (long-running internals, live state vs counters, startup configuration disclosure, decision/invariant approach states, failure-mode visibility). States the discipline: every operation projected to take >1 min in production must emit periodic progress before being considered shippable.
- **`docs/limits/cognitive-orchestrator-absent.md`** (`9181453`) — architectural deferral. ADR-005 names James as the cognitive orchestrator; until it exists in code, every Sky Omega session depends on a human reviewer applying EEE in real time to gate LLM expression through substrate measurement before action. Three caught-by-human cases in a single 24-hour window (atom-store dispatch bug, FD-cap raise reflex, wrong-constant chunk-size commit) demonstrate the structural risk.
- **`docs/limits/observability-coverage-gap.md`** (`39df7a0`) — register entry that gates promotion of new long-running work on the discipline.
- **`docs/limits/spill-blocks-parser.md`** (`993d207`) → promoted **Triggered** in `8864baa`. Cycle 8 measured 38% of parser wall-clock blocked on sort (3,923 spills × ~5 sec each = ~5.5 h of 14 h 15 m parser). Sort:write 12-16:1 cross-scale (10M / 100M / 1B / 21.3B). Mitigation: pipelined spill (worker thread + double buffer) — Round 2 candidate, evidence-justified.
- **`docs/limits/external-merge-intermediate-disk-pressure.md`** (`a0a6e91`) — peak intermediate disk volume (~5 TB at 21.3B). Mitigation: prefix-compress chunk records (extends ADR-034 Round 2's output-side compression to the intermediate layer).
- **`docs/limits/intermediate-cleanup-deferred-to-run-end.md`** (`7ebe8ad`) — **Triggered** during cycle 8 drain phase. 3.6 TB of post-merge occurrence chunks held until run end instead of merge end. Cycle 8 came within ~600 GB of the min-free-space abort during drain on a 7.3 TB host; smaller hosts would have aborted. Cause: `SortedAtomBulkBuilder._ownsTempDir = false` when `QuadStore` provides explicit tempDir; no phase-transition cleanup hook fires. Mitigation: phase-transition cleanup hooks at end of `MergeAndWrite` or incremental delete as `ChunkReader.MoveNext` returns false.
- **`docs/limits/trigram-drain-cap-eviction.md`** — Latent (Monitoring). Cycle 8 trigram drain processes 10,456 chunks vs 8K cap → ~23% miss rate, ~3-4 h overhead. Mitigation: larger trigram chunks (1 GB → ~2,000 chunks ≪ cap) or hierarchical merge.
- **`docs/limits/runtime-fd-detection.md`** — Latent. Hard-coded 8K cap is conservative outside macOS launchd context. Linux (typical FD limit 65K) leaves ~57K unused. Mitigation: `getrlimit(RLIMIT_NOFILE)` via P/Invoke at pool construction.
- **`docs/validations/adr-034-21b-2026-05-06.md`** (`ee265a6`) — cycle 8 validation report. All measured numbers across 8 phases. Compared to Phase 6 baseline (85 h v1 retired): 2.0× wall-clock improvement, 42% atom-store size reduction (99 GB vs ~170 GB) via prefix compression + sorted layout. Six Round 2 optimization candidates with evidence-justified estimated wins.
- **`tools/smoke-test-21b-r1.cs`** (`1ddb0ba`) — file-based dotnet script that verifies the cycle 8 substrate is queryable end-to-end. Five checks (open store, statistics, bounded SELECT, predicate-bound GPOS lookup, trigram FILTER text:match). Captures the dedup baseline: 21.32 B triples loaded → 20,935,927,828 quads stored (1.79% RDF set-semantics dedup). Future r2 ingest should land within 0.01% of this number.

### Fixed
- **Cycle 1 / cycle 4 / cycle 8 trigram-drain FD-ceiling crashes** — same crash mode at chunk-010131 across three different code paths. Fix layered in three commits:
  - `b2d4e97` — `BoundedFileStreamPool` wired into `SortedAtomStoreExternalBuilder.MergeAndWrite` (the atom-merge path).
  - `97d6ad6` — pool sized to chunk count instead of fixed 64.
  - `dddfda3` — same pool wired into `ExternalSorter<T>.Merge` (the trigram-drain path that the original fix didn't cover; surfaced as the cycle 8 trigram-drain crash).
  - `880bfe1` — cap lowered 32K → 8K. The 32K theoretical cap (based on `kern.maxfilesperproc`) is fictional in practice — macOS launchd applies ~10,240 effective FD soft limit to spawned children regardless of `ulimit -n` showing 1M+. 8K leaves comfortable headroom under that.
  - The full audit forced by Martin (`Are there more FD error risks? You obviously don't look for that? Why?`) revealed that the architectural pattern (k-way merge over many spilled chunks opening each via FileStream) was the load-bearing class, not the individual sites. Both surviving merge paths are now pool-wired with consistent sizing policy.
- **Profile-derived AtomStore — dispatch bug surfaced cycles 1-3** — `--profile Reference` silently used HashAtomStore for cycles 1, 2, 3 because the launch command lacked `--atom-store Sorted`. The atom-merge code path was running on the legacy hash-table architecture even though the docs, ADRs, and validation runs all assumed Sorted. Resolved by removing the `--atom-store` flag entirely (`e8fa14f`); Profile is now the single source of truth and illegal combinations are unrepresentable.
- **Constant duplication — chunk-size unification** (`07102cb`). The first chunk-size bump (`4b7663c` from 256 MB to 1 GB) only updated `SortedAtomStoreExternalBuilder.DefaultChunkSizeBytes`; the production bulk-load path goes through `SortedAtomBulkBuilder` which had its own duplicate constant. Cycle 5 chunk-rate matched cycle 4 exactly (911 chunks at 1.16 B → ~17 K projected) instead of the ~4 K projection — caught the bug. Fix: `SortedAtomBulkBuilder.DefaultChunkBufferBytes` is now a const-of-const reference to `SortedAtomStoreExternalBuilder.DefaultChunkSizeBytes`.

### Validated
- **First successful 21.3 B Reference + Sorted bulk-load + rebuild** (`docs/validations/adr-034-21b-2026-05-06.md`). Substrate at `~/Library/SkyOmega/stores/wiki-21b-ref-r1`: atoms.atoms 99 GB, atoms.offsets 30 GB, gspo.tdb 1.0 TB, gpos.tdb 1.0 TB, trigram.posts 4.6 GB, total ~2.13 TB. Index state Ready. 21,316,531,403 triples loaded, 20,935,927,828 quads stored after RDF set-semantics dedup (1.79%), 4,005,235,528 unique atoms.
- **Smoke test passed end-to-end:** open store 10 ms, statistics <1 ms, bounded SELECT 16 ms, predicate-bound GPOS query 1-6 ms, trigram FILTER `text:match("Stockholm")` 11 s cold returns 5 real Wikidata literal matches with proper `@nb`/`@sv`/`@pt` language tags.
- **Cross-scale sort:write ratio measured:** 12.2 : 1 (10M), 15.8 : 1 (100M), ~14:1 (1B), ~13:1 (21.3B). Sort dominates spill — pipelined-spill optimization is evidence-justified, not projection-justified.
- **Three-regime merge behavior at 21.3 B** (`urn:sky-omega:pattern:merge-three-regimes` in Mercury): warmup ~0.3 M/s, steady-state ~1.0-1.5 M/s, long-tail-cold-cache ~0.2-0.5 M/s. 1 B run merged at ~6 M/s sustained because 184 GB intermediate fit in 128 GB RAM; 21.3 B's 4 TB intermediate doesn't fit, hence the structural inflection. Pattern only emerges past the cache-fit boundary — the 1 B trace cannot surface it.
- **Auto-pool design validated at 21.3 B atom-merge:** zero evictions across 64 billion `pool.Get()` calls. Hit rate exactly 1.000000.
- **8 K cap fix validated at 21.3 B trigram drain:** 10,456 chunks > 8 K cap → ~23% miss rate, ~3-4 h overhead. No crash. Drain completes in 8 h 24 m at sustained 7.5 M/s.

### Documented
- **ADR-006: MCP Surface Discipline → Completed** (`79d6617`). Implementation verified shipped in `432f613`: `mercury_prune` removed from MCP tool surface; comment at `MercuryTools.cs:173` documents the deliberate exclusion.
- **ADR-007: Sealed Substrate Immutability → Completed** (`79d6617`). Implementation verified shipped in `432f613`: `PruneEngine.cs:44` rejects Reference profile at plan time with re-creation guidance message; `PruneEngineTests.cs:185` asserts ADR-007 reference appears in error.
- **`docs/limits/spill-blocks-parser.md` Latent (Monitoring) → Triggered** with cycle 8 measurements (38% sort-blocked, 12-16:1 sort:write cross-scale).
- **`docs/limits/intermediate-cleanup-deferred-to-run-end.md` Triggered** (cycle 8 came within ~600 GB of min-free-space abort during drain).
- **`docs/architecture/technical/bulk-load-flow.md` updated with measured-at-21.3B numbers** (Stage 5 atom-merge 15h20m, Stage 8a GPOS 60min32s, Stage 8c trigram drain 8h24m).

### Behavioral discipline (memory + Mercury)

Cycle 8 also surfaced behavioral discipline gaps that Mercury captured for future Sky Omega instances. Memory entries added:

- **`feedback_resource_limit_class_audit.md`** — every interaction with an OS-enforced resource is mandatory to mind. One occurrence is too many. Plurality is a symptom; the discipline is upstream. Three FD crashes at chunk-010131 cost days because each was treated as a local fix. Sharpened from "plurality is the danger signal" per Martin's correction 2026-05-05: the rule is mandatory minding of every interaction, not threshold-based detection of plurality.
- **`reference_resource_limits_checklist.md`** — catalog of OS-enforced ceilings (FDs, memory, threads, mmap, sockets, ephemeral ports, disk, inodes) with macOS-specific binding limits and the trust gap (`ulimit -n` 1M vs launchd-spawned process ~10K).
- **`feedback_force_third_option.md`** updated — sharpened with cycle 8's reinforcement: when offering options, force a third before deciding; two-option framings share a hidden axis; the third path requires stepping off it.

Mercury observations in graph `<urn:sky-omega:session:2026-05-05>`:
- `urn:sky-omega:pattern:resource-limit-class-audit` — the canonical pattern with three exemplar incidents (cycle 1, cycle 4, cycle 8 trigram).
- `urn:sky-omega:pattern:merge-three-regimes` — the architectural pattern surfaced by cycle 8.
- `urn:sky-omega:pattern:third-path-dimension-shift` — sibling cognitive pattern reinforced by today's audit.
- `urn:sky-omega:incident:cycle8-21b-instrumented-2026-05-04` + `urn:sky-omega:incident:cycle8-trigram-fd-crash-2026-05-05` — the run and the crash.
- Five observations cross-referencing the patterns to incidents and fixes.

## [1.7.47] - 2026-04-30

### Added
- **ADR-006: MCP Surface Discipline — Destructive Operations Excluded.** Top-level cross-cutting decision (not Mercury-specific): MCP-exposed tools must not include operations whose effects an AI shouldn't initiate autonomously. Classification framework: tools are scored along reversibility (reversible / recoverable-with-source / irreversible) × authority (informational / advisory / operative). Permitted on MCP iff `(reversible OR recoverable) AND (informational OR advisory)`. First implementation: `mercury_prune` removed from `MercuryTools.cs`. `mercury_update` retained — per-session-graph isolation makes it `recoverable / operative-with-isolation`, and the AI's reflexive-memory discipline is the substrate's reason for being. DrHook MCP surface to be audited per this ADR when the DrHook engine ADR ships. Operationalizes the governed-automation thesis at the tool-surface boundary. (`432f613`)
- **ADR-007: Sealed Substrate Immutability — Re-create, Don't Modify.** Top-level cross-cutting decision (not Mercury-specific): sealed substrates expose data via re-creation, not in-place modification. Mercury Reference is the first concrete instance. Generalizes ADR-029 Decision 7's session-API rejection to also reject pruning (which would mutate via the dual-instance copy-and-switch). To produce a filtered subset, bulk-load source data into a new Reference store with `--exclude-graphs / --exclude-predicates`; the original sealed snapshot remains queryable. ADR-034 Decision 7's single-bulk-load constraint was the structural blocker that made Reference pruning latent — `PruneEngine.Execute` now rejects at plan time with `PruneResult { Success = false, ErrorMessage = "...ADR-007..." }` pointing to the re-creation alternative. Future: applies to sealed Minerva model weights, possibly DrHook attached-process snapshots. (`432f613`)
- **PropertyPath grammar refactor — three shapes closed.** WDBench paths+c2rpqs surfaced 12 of 1,199 queries (1.0%) hitting property-path grammar combinations the W3C SPARQL 1.1 conformance suite did not exercise: Shape 1 `^(P){q}` (inverse-quantified single predicate), Shape 2 `^((A|B)){q}` (inverse-quantified alternative), Shape 3 `(^A/B)` and `((^A/B)){q}` (sequence with inverse-prefix first leg). `ParsePredicateOrPath` was structured so that only base-term primaries reached the trailing-modifier composition stage. Refactor extracts `ApplyPathExprModifiers` — every primary returns through a single composition stage that handles trailing quantifier (with proper `IsInverseGroup` flag for `^(X){q}`) plus sequence/alternative composition via the existing `CheckGroupedPathContinuation` helper. Inverse primaries now compose normally with anything that follows. New `PropertyPath.IsInverseGroup` field marks `Grouped*` AST nodes that originated from `^(X){q}` or `^iri{q}` — the runtime walker uses this to walk each inner step in inverse direction. (`1be7a4d`)
- **`ComposeQuantifiers` algebraic-collapse helper.** SPARQL transitive-closure idempotence reduces `((P){q1}){q2}` shapes at parse time so the runtime never sees nested quantifiers in property-path content. Reduction table: `any *X = *`, `+/?-mix = *`, `++ = +`, `?? = ?`. Justification per SPARQL semantics: `id ∪ P+ = P*`, `id ∪ P ∪ P² ∪ ... = P*`. Closed a W3C pp37 (Nested (*)*) regression introduced by an intermediate parser state during the refactor — caught by full SPARQL 1.1 conformance (423 tests) before commit. (`1be7a4d`)
- **PropertyPathRegressionTests — `PropertyPathShapes_ParseAndExecuteCorrectly`.** Eight assertions covering all three grammar shapes (bound-subject + Case 2 bound-object) against small fixtures. Verifies BOTH parse success AND execution correctness — protects against regressions of either kind. (`1be7a4d`)
- **PruneEngineTests — `Execute_ReferenceProfile_IsRejectedWithGuidance`.** Bulk-loads a tiny Reference store via `QuadStorePool` with `Profile=Reference`, invokes `PruneEngine.Execute`, asserts rejection with `Success=false`, asserts ADR-007 reference and `--bulk-load` re-creation alternative present in the error message, asserts `QuadsScanned=0 / QuadsWritten=0` (rejection happens before transfer begins). (`432f613`)

### Fixed
- **PropertyPath runtime walker — unified, zero-GC rewrite.** `ExecuteGroupedSequence` (forward), `ExecuteInverseGroupedSequence` (reverse), and `DiscoverGroupedSequenceStartNodes` were three near-duplicate methods that split content on `/` with only IRI-bracket depth tracking — none handled paren-wrapped content, top-level alternatives, or per-leg `^` prefixes. Replaced by a single `WalkPathContentInto` walker with recursive discrimination: top-level `|` → union over branches; top-level `/` → sequence chain (legs in reverse order for inverse-of-sequence, with each leg's direction also flipped); atomic predicate, optionally `^`-prefixed. Operator depth tracked across both `<>` (IRI brackets) AND `()` (group nesting). Zero-GC discipline restored: no `contentStr.ToString()`, all parsing on spans into `_source`; range tables in `stackalloc int[32]`; `HashSet<string>.GetAlternateLookup<ReadOnlySpan<char>>` avoids per-match `ToString()`; frontier sets (`_walkerCurrent`, `_walkerNext`) reuse fields between calls. `DiscoverGroupedSequenceStartNodes` paralleled the rewrite — `DiscoverContentStartNodes` recursively descends into path content honoring paren depth, top-level alternatives, per-leg `^`. (`1be7a4d`)
- **PropertyPath runtime — Case 2 (object-bound) binding silent failure.** `MoveNextTransitive` always emitted bindings as `(Subject = _startNode, Object = targetNode)` regardless of which end of the pattern was bound. Correct for Case 3 (`<subj> path ?x` — `_startNode` IS the subject). Wrong for Case 2 (`?x path <obj>` — `_startNode` is the bound OBJECT value, so the binding tries to match the literal object pattern against the WALKED node, which fails). Symptom on `wiki-21b-ref`: paths/00656-00659 + c2rpqs/00504 returned 0 rows in <1 ms — silent failures masquerading as completions. Real result is 39 K rows of ancestors-of-bound-object via the inverse-quantified alternative. Fix: `_startedFromObject` flag set in `InitializeTransitive` Case 2; binding swap in three sites (grouped branch + simple branch + simple-path enumerator direction); BFS frontier expansion direction flip. On `wiki-21b-ref` under 1.7.47: 00656=39,915 rows in 6.80s, 00657=39,272 in 2.20s, 00658=39,915 in 100ms, 00659=39,272 in 95ms — silent zero-row failures became real, correct, timed query work. Latent for unknown duration; W3C SPARQL 1.1 conformance suite did not exercise the shape. (`1be7a4d`)

### Validated
- **WDBench cold baseline against the hardened substrate (`wiki-21b-ref`, full Wikidata, 21.3 B triples).** 11h 30m total wall-clock (paths 5h 24m, c2rpqs 6h 6m). 1,199 queries (660 paths + 539 c2rpqs). **0 parser failures** (all 12 grammar gaps closed). 544 completed (45.4%), 655 timeouts (54.6%) — every one of 655 timeouts closed between 60.000 s and 63.620 s, cancellation contract honored at scale. Latency p25 = 4.09 ms, p50 = 45.05 ms, p75 = 1.39 s, p90 = 12.82 s, p95 = 29.85 s, p99 = 49.50 s, max = 59.82 s. Counterintuitive vs 1.7.46: completed count went DOWN (602 → 544) because 12 previously-parser-failed queries now actually execute, and 5 silent-zero-row Case 2 failures became real query work. Fidelity went up — each completion is now genuinely correct, each timeout honest. The "better" 1.7.46 numbers included silent failures masquerading as completions. Note: this is against full Wikidata, not the truthy subset that QLever / Virtuoso WDBench numbers use — see [memos/2026-04-30-latent-assumptions-from-qlever-comparison.md](memos/2026-04-30-latent-assumptions-from-qlever-comparison.md) for comparison framing. Sealed: `docs/validations/wdbench-paths-21b-2026-04-29-1747.jsonl` + `docs/validations/wdbench-c2rpqs-21b-2026-04-29-1747.jsonl`. (`1be7a4d`)

### Documented
- **`docs/limits/cancellable-executor-paths.md`** — Triggered → Resolved (1.7.46/1.7.47). Audit framework: cancellation-token coverage cannot rely on hand-curated site lists; future tooling (Roslyn analyzer or CI-time grep) should flag `while (...MoveNext())` over `TemporalResultEnumerator` without a `ThrowIfCancellationRequested()` check in scope.
- **`docs/limits/property-path-grammar-gaps.md`** — Triggered → Resolved (1.7.47). Inventory reconciled against the 1.7.47 rerun: 10 paths failures + 2 c2rpqs failures = 12 total (matches the original count, distribution shifted from the parse-only paths-only sweep).
- **Roadmap updated.** [docs/roadmap/production-hardening-1.8.md](docs/roadmap/production-hardening-1.8.md): 1.7.46 + 1.7.47 entries added to the Progress table; Phase 7c WDBench cold-baseline checkbox now references the sealed artifact.

## [1.7.46] - 2026-04-29

### Fixed
- **SPARQL property-path executor cancellation gap — phase 1: 8 sites.** WDBench cold-baseline observation: c2rpqs query 00137 reported `elapsed_us = 17,495,488,600` (4 h 51 m) for a 60 s timeout cap; the paths category lost ~547 of 660 events to the same hang shape. Static audit identified eight unbounded inner loops in property-path runtime evaluators that walked `TemporalResultEnumerator.MoveNext` without sampling the cancellation token — the token would fire, but the executor wouldn't yield until the loop completed naturally (hours, at 21.3 B triples). Sites patched: `TriplePatternScan.cs` — `ExecuteGroupedSequence` inner loop, `ExecuteInverseGroupedSequence` inner loop, `DiscoverGroupedSequenceStartNodes` whole-predicate scan, `InitializeTransitive` `discoveryEnumerator` loop, `InitializeTransitive` `allTriplesEnumerator` loop (worst offender at scale — whole-graph scan for `ZeroOrMore` reflexive bindings), `MoveNextTransitive` BFS inner loop. `SlotBasedOperators.cs` — `MoveNextSlot` main enumerator loop, `MoveNextTransitive` inner BFS loop, `TryAdvanceEnumerator` helper. Each loop body now opens with `QueryCancellation.ThrowIfCancellationRequested()` — a thread-static read with `[MethodImpl(AggressiveInlining)]`, essentially free per iteration. Bounds worst-case unbounded-hang to one B+Tree node walk plus the token check. New regression test `PropertyPathRegressionTests.TransitivePath_HonorsCancellationToken` exercises every patched site through a 500-node chain with a pre-cancelled token. (`527016f`)
- **SPARQL property-path executor cancellation gap — phase 2: 4 more sites.** First 1.7.46 rerun on the cold baseline hung indefinitely on paths/00120 despite the phase-1 fix. Static re-audit of all `while (...MoveNext())` loops in `src/Mercury/Sparql/Execution/` found four unguarded `TemporalResultEnumerator` iterations the eight-site sweep missed: `MultiPatternScan.TryAdvanceEnumerator` (sequence-decomposed property paths, primary culprit), `TriplePatternScan.ExecuteGroupedAlternativeFirstStep` (intermediates from `(A|B|...)` first leg of sequence path), `QueryResults.Patterns.cs.MaterializeAllSimple` and `MaterializeExistsQuerySimple` (FILTER EXISTS materialization). Same shape as phase 1; mechanical 1-line additions. Full SPARQL test suite green at 1,586 tests after both phases. (`963340c`)

### Added
- **WDBench rerun harness fixes.** `WdBenchRunner` correctly classifies harness-cancelled queries as `timeout` rather than `failed` (already in 1.7.45; carried into 1.7.46 reruns). Per-category JSONL output split (`wdbench-paths-21b-2026-04-29.jsonl` + `wdbench-c2rpqs-21b-2026-04-29.jsonl`) so filenames like `00001.sparql` overlapping between paths/ and c2rpqs/ don't lose category info.

### Validated
- **WDBench cold baseline against `wiki-21b-ref` — first WDBench run (pre-cancellation-fix).** 1,712 records emitted before the c2rpqs/00137 hang dominated the wall-clock. Surfaced both the cancellation gap (above) and 12 property-path parser grammar gaps (deferred to 1.7.47). Sealed as the pre-fix reference: `docs/validations/wdbench-cold-baseline-21b-2026-04-27.jsonl`. The 1.7.46 rerun (`wdbench-paths-21b-2026-04-29.jsonl` + `wdbench-c2rpqs-21b-2026-04-29.jsonl`) sits on top of the cancellation fix but BEFORE the grammar-gap closure and the Case 2 binding fix — completed: 602/1,199, parser-failures: 12, completion-rate inflated by the silent Case 2 zero-row failures (which 1.7.47 surfaces as either real completions or honest timeouts). (`527016f`, `963340c`)

### Documented
- **`docs/limits/cancellable-executor-paths.md`** — Triggered. Full root-cause analysis of the cancellation gap, observed instances on the 04-27 baseline, candidate mitigations.
- **`docs/limits/property-path-grammar-gaps.md`** — Triggered. Three shape combinations (`^(P){q}`, `^((A|B)){q}`, sequence-with-inverse-first), 12 affected queries, parse-only sweep methodology, structural-fix recommendation pointing toward a compositional `ParsePredicateOrPath` refactor.

---

## [1.7.45] - 2026-04-27

### Added
- **ADR-036 Phase 7b: BCL-only bzip2 streaming decompression.** `BZip2DecompressorStream` lands as a wholly new `src/Mercury/Compression/` subdirectory (1,453 lines). Implements CRC32, BitReader, RLE1, MTF, Huffman, and BWT inverse from the bzip2 spec — no third-party dependency. Validated end-to-end at 1 B Reference on 2026-04-27 (`docs/validations/adr-035-phase7a-1b-2026-04-27.md`): bz2 decompression at **33 MB/s steady-state** with 4× headroom over the parser's ~8 MB/s consumption. The CLI `--bulk-load` path now accepts `.ttl.bz2` directly — no upstream decompression step needed. Decompression is the streaming-source-decompression item in `docs/limits/streaming-source-decompression.md` graduating from Latent to Completed. Phase 7b Completed. (a062d86, ff46eed, 873034f, 9a9458e, 7bba720, 8e0c688)
- **ADR-034 Phase 1A through 1B-5c: SortedAtomStore for Reference.** Substrate work for QLever-style alphabetical-vocabulary atom store. Phase 1A extracts the `IAtomStore` interface and renames the existing implementation to `HashAtomStore` (`46adbf7`). Phase 1B-1+1B-2 ships the `SortedAtomStore` read-side (mmap-backed `{base}.atoms` + `{base}.offsets`, dense alphabetical IDs, binary-search lookup) plus the in-memory `SortedAtomStoreBuilder` (`2dbbcdd`). Phase 1B-3 wires profile dispatch in `QuadStore.Open` on the new `StoreSchema.AtomStore` field plus the Decision 7 single-bulk-load enforcement gate (`d217103`). Phase 1B-4 adds `SortedAtomStoreExternalBuilder` — chunked spill + k-way merge for past-RAM vocabularies (`6e20bf2`). Phase 1B-5a introduces `SortedAtomBulkBuilder` — the two-pass deferred-resolution orchestrator that buffers atoms during ingest, sorts at finalize, replays resolved (G,S,P,O) IDs into the GSPO external sorter (`1acd0ca`). Phase 1B-5b wires `SortedAtomBulkBuilder` into `QuadStore`'s `BeginBatch`/`AddCurrentBatched`/`CommitBatch` surface; CommitBatch finalizes the builder, disposes the placeholder atom store, reopens over fresh vocab files (`297a788`). Phase 1B-5c surfaces the CLI plumbing — `StorageOptions.AtomStore`, `mercury --atom-store <Hash|Sorted>` (`485acfa`). Phase 1B-5d (disk-backed AssignedIds for >100 M scale) and Phase 1B-6 (gradient validation 1 M / 10 M / 100 M against `HashAtomStore` baseline) remain.
- **ADR-035 Phase 7a Completed.** Closes the production-hardening Phase 7a metrics infrastructure ADR after the 1 B Reference end-to-end validation: 22,256 JSONL records emitted across all four metric channels (`LoadProgress`, `RebuildProgress`, atom-store events + state samplers, `ProcessState`) with correct schema and timing. (`3fa6409`)
- **WDBench cold-baseline harness** (`benchmarks/Mercury.Benchmarks/WdBenchRunner.cs`). Per-query timeout + cancellation discipline, captures elapsed time + result-row count, emits per-query and per-category JSONL summary records compatible with the existing metrics pipeline. Default 5-min timeout, configurable. (`9485d7d`)
- **`tools/fetch-wdbench.sh`** downloads the WDBench query suite from MillenniumDB (Buil-Aranda, Hernández, Hogan et al.) and splits per-query files. 2,658 queries across five categories. (`32df56d`)

### Fixed
- **SPARQL property-path planner crash on synthetic SequencePath terms.** `QueryPlanner.ComputeVariableHash` called `Fnv1a.Hash(source.Slice(term.Start, term.Length))` on every `Term` it received. SequencePath expansion synthesizes intermediate variables with `Term.Start = -(seqIndex + 200)` as a marker — there is no source-text slice to hash for those. Result: `ArgumentOutOfRangeException` 95% of the time on the WDBench `c2rpqs` category. Fix: detect `term.Start < 0` and use the negative Start as a stable hash; collisions across synthetic kinds are avoided by the +200/+400 offsets the parser already applies. Two-line fix; regression test `PropertyPathRegressionTests.SequenceWithZeroOrMore_DoesNotThrow` covers it. (`0c2f88b`)
- **`WdBenchRunner` misclassified harness-cancelled queries as failures.** When `cts.IsCancellationRequested`, the runner now emits `status: "timeout"` rather than `status: "failed"`. Aligns the metrics record with the operational truth: a 60-second cap is the timeout policy, not a query bug. (`0c2f88b`)
- **`RadixSort.SortInPlace` allocated 72 bytes per call from `stackalloc int[N] { ... }` initializer-list syntax.** ADR-032 contracts that the sort itself never allocates; rebuild paths sort millions of ~16 M-entry chunks, so 72 bytes × millions = GB-scale GC pressure that would have invalidated the ADR-032 latency story. Root cause: .NET 10 codegen for `stackalloc int[N] { initializer-list }` emits a per-call heap allocation regardless of N. Replaced with `stackalloc int[N];` + explicit indexed assignment at both ReferenceKey and TrigramEntry overload sites; allocation drops from 72 → 0 bytes/call across N ∈ {2, 10, 100, 1000}. Two zero-allocation regression tests now hold; full Mercury.Tests suite green at 4,331 passing. (`56f46be`)

### Documented
- **CHANGELOG backfill — 1.7.31 through 1.7.44 entries** for the production-hardening Phase 1-5 work, ADR-031 Dispose gate, ADR-032 radix external sort, ADR-033 bulk-load radix, and Phase 6 close-out (this commit).
- **README banner restructured** from a single dense paragraph to a scannable Phase 6 / Phase 7 hierarchy with bullet structure and a "Read more" link list. (`ae27226`)
- **STATISTICS.md and README.md refreshed to 1.7.45.** Mercury source 78,878 → 82,506 lines; Storage 9,456 → 10,949 (ADR-034 SortedAtomStore additions); Mercury.Abstractions 721 → 974 (`IAtomStore`, `AtomStoreImplementation`); +2,742 line `Diagnostics` row (Phase 7a metrics); +1,453 line `Compression` row (Phase 7b bz2). Tests 4,205 → 4,331. Removed `DrHook.Tests` row (project deleted 2026-04-06). Grand total 188,067 → 196,999. (`029c936`)
- **Article: "What Compounds — Notes on Sky Omega's First Four Months."** Peer to the 21.3 B Wikidata article. Where that one was the artifact, this one is the recipe — eight practices that produced substrate-grade output in four months of mostly-spare-time work. (`781a780`)
- **`docs/limits/per-index-subdirectory-layout.md`** entry: Mercury's flat store layout makes per-file symlinks fragile under file-replace patterns. Subdirectory-per-index (`gspo/data.tdb` instead of `gspo.tdb`) makes symlinks robust at the directory boundary. Latent until per-volume bandwidth becomes binding (WAL/data split, per-index placement, backup granularity). (`ec930c8`)

## [1.7.44] - 2026-04-22

### Added
- **ADR-035 Phase 7a: production-grade observability infrastructure.** Four metric channels under `src/Mercury/Diagnostics/` (~2,742 lines total). **Phase 7a.0** establishes the `IObservabilityListener` interface and `JsonlMetricsListener` writer wired through `QuadStore` (`1436239`). **Phase 7a.1 (Category A — rebuild progress)** emits `RebuildProgress` per-sub-phase records during `RebuildSecondaryIndexes`, with named sub-phases (`gpos.scan`, `gpos.sort`, `gpos.write`, `trigram.*`) so the silent middle hours of a 21 B rebuild become observable (`9395920`). **Phase 7a.2 (Category G — process-level state)** adds the `ProcessStateProducers` periodic sampler (GC heap, LOH, RSS, free disk space at the store path) on a configurable interval, default 0 (off) (`3ead8ed`). **Phase 7a.3 (Category B — atom-store metrics)** registers atom-store discrete events (`AtomStoreRehash`, `AtomStoreFileGrowth`) and state samplers (`AtomStoreState` — intern rate over interval, current load factor, mean probe distance) directly through `IAtomStore` so both `HashAtomStore` and the future `SortedAtomStore` can emit the same shape (`4ce1712`). The CLI `--metrics-out <file>` and `--metrics-state-interval <seconds>` flags expose all four channels uniformly. End-to-end validated at 1 B Reference: 22,256 JSONL records, schema-conformant across all channels, no observable runtime overhead.
- **ReferenceQuadIndex: BulkMode mmap floor 256 GB → 1 TB.** The 21.3 B Wikidata projection puts a single GPOS B+Tree at ~600-800 GB; the existing 256 GB initial mmap floor would have triggered ~3 grow-and-remap cycles during the bulk drain, each adding latency and disrupting steady-state I/O. Bumping the floor to 1 TB lets the 21.3 B run sail through without a remap. Cognitive profile and smaller Reference loads unaffected — the 1 TB is a mmap reservation in sparse files; physical disk usage is bounded by actual writes. (`aa35514`)

### Validated
- **Phase 6 — 21.3 B Wikidata Reference profile, end-to-end on a single laptop.** Completed 2026-04-25 22:32 at **85 h 35 m wall-clock**. 21,260,051,924 triples ingested + 17,029,283,265 GPOS entries + 7,457,242,193 trigram entries built. Bulk-load 73.93 h @ 80,091 triples/sec average; rebuild 11.65 h. Hardware: M5 Max, 18 cores, 128 GB unified memory, internal NVMe — no RAID, no add-in cards, consumer laptop. Software: .NET 10, Mercury 1.7.44, BCL-only core. Storage: ~2.5 TB physical / 4.1 TB logical mmap (sparse on APFS). Past Blazegraph WDQS reference ceiling (~12-13 B) by ~63%. Sealed-artifact query-side validation followed 2026-04-26 (`docs/validations/21b-query-validation-2026-04-26.md`): both GSPO and GPOS indexes correct at 21.3 B; cold-cache `LIMIT 10` queries in tens of milliseconds; `wdt:P31` instance-of bound queries return real Wikidata instances. **The capacity dimension of production hardening is empirical, not estimated.** Article: `docs/articles/2026-04-26-21b-wikidata-on-a-laptop.md`. Production-hardening Phase 6 milestone closed (`3628a86`).

### Documented
- **`docs/limits/` register established.** New documentation category for items past Emergence + Epistemics but pre-Engineering — surface latent issues by design rather than burying them in ADR Consequences sections that go invisible after the ADR is marked Completed. Initial seed entries: `predicate-statistics-memory.md`, `hash-function-quality.md`, `bit-packed-atom-ids.md`, `bulk-load-memory-pressure.md`, `streaming-source-decompression.md`, `rebuild-progress-observability.md`, `metrics-coverage-review.md`, `btree-mmap-remap.md`, `reference-readonly-mmap.md`, `sorted-atom-store-for-reference.md`. (`c11937a`, `f5babfd`, `09d39cc`, `b63ca7b`)
- **`docs/articles/2026-04-26-21b-wikidata-on-a-laptop.md`** — public framing of Phase 6, 169 lines, anchored on reproducible numbers. (`6ee6d3b`)

## [1.7.43] - 2026-04-22

### Added
- **ADR-033: bulk-load radix external sort.** Replaces the inline-secondary-write Reference bulk path with a radix-external-sort architecture analogous to ADR-032's rebuild path: the bulk loader buffers `(G, S, P, O)` records into chunked `ReferenceKey` arrays, spills via `RadixSort.SortInPlace` + `ExternalSorter<ReferenceKey, ReferenceKeySorter>` to `Path.GetTempPath()`, then drains the merged stream sequentially into `_gspoReference` via `AppendSorted`. Eliminates the page-cache thrash that the original GSPO+GPOS-inline path suffered from past 100 M triples (the ADR-029 gradient documented this collapse from 210 K → 31 K triples/sec). 1 B end-to-end validated: bulk + rebuild **~3h 57m baseline → 60m 36s** (3.92× combined). Three independent confirmations of the Phase 5.2 hypothesis across three code paths (GPOS rebuild, trigram rebuild, bulk load). `docs/validations/adr-033-phase5-bulk-radix-2026-04-22.md`. (`51c3776`)

## [1.7.42] - 2026-04-22

### Added
- **ADR-032 Phase 4: trigram rebuild via radix external sort.** Same shape as Phase 3 GPOS rebuild but with `TrigramEntry` (12-byte sort key: 4-byte uint Hash + 8-byte signed long AtomId) instead of `ReferenceKey`. The trigram portion of `RebuildSecondaryIndexes` previously did per-bucket allocations and write-amplified random posting-list writes; now it scans atoms once, emits `(Hash, AtomId)` records into a chunked sorter, then drains the merged stream into the trigram index in sequential order. Wall-clock 100 M Reference rebuild **457 s → 48.64 s** (9.4× faster); trigram portion 17× faster. Both indexes (GPOS via Phase 3, trigram via Phase 4) now hit NVMe sequential bandwidth — peak iostat 2,463 MB/s (7.5× the baseline 327 MB/s). Total rebuild speedup vs 1.7.38 baseline: **10.5×**. `docs/validations/adr-032-phase4-trigram-radix-2026-04-22.md`. (`49093df`)

## [1.7.41] - 2026-04-22

### Added
- **ADR-032 Phase 3: GPOS rebuild via radix external sort.** Replaces the comparator-based sort-insert (reverted in 1.7.38) with the new `RadixSort` + `ExternalSorter` chain. GPOS rebuild now scans `_gspoReference`, emits `ReferenceKey` records permuted to GPOS order, sorts via radix into chunks, k-way-merges the chunks, and drains into `_gposReference` via `AppendSorted` — all sequential I/O on the rebuild side. Wall-clock 100 M Reference rebuild **511 s → 457 s**; GPOS portion alone ~3× faster (76 s → 24 s). Peak iostat 2,463 MB/s (vs 327 MB/s baseline). Trigram portion still on the old path at this version; Phase 4 fixes that. `docs/validations/adr-032-phase3-gpos-radix-2026-04-22.md`. (`ff3af49`)

## [1.7.40] - 2026-04-21

### Added
- **ADR-032 Phase 2: `ExternalSorter<T, TSorter>` — chunked spill + k-way merge.** Generic external-sort primitive backing both rebuild and bulk-load radix paths. Buffers up to a per-chunk byte budget in memory (default 256 MB), sorts the chunk in place via `RadixSort.SortInPlace`, spills to a numbered temp file, repeats; on `Drain`, opens all chunks and merges via a `PriorityQueue<TElement, TPriority>` k-way merge. Caller-owned scratch buffer; zero allocations inside the merge loop. Used by Phase 3 (GPOS rebuild), Phase 4 (trigram rebuild), and ADR-033 (bulk-load) without modification. (`9c9fee2`)

## [1.7.39] - 2026-04-21

### Added
- **ADR-032 Phase 1: `RadixSort` primitive for `ReferenceKey` and `TrigramEntry`.** LSD radix sort with 8-bit digits, signed-long bias (XOR 0x80 on MSB bytes for sign-correct ordering), and skip-trivial-passes optimization (a single bucket holding all entries means the byte is constant — distribute pass becomes a no-op). Caller-owned scratch span, same length as data. 256-bucket histogram + prefix-sum offsets via `stackalloc uint[256]`. Two specialized internal entry points: `SortInPlace(Span<ReferenceKey>, Span<ReferenceKey> scratch)` and `SortInPlace(Span<TrigramEntry>, Span<TrigramEntry> scratch)`. New `TrigramEntry` struct under `Storage/` with explicit Pack=1 layout. (`5fd32e2`, `5fd32e2`)

## [1.7.38] - 2026-04-21

### Reverted
- **ADR-030 Phase 2 (parallel rebuild via broadcast channel) and Phase 3 (sort-insert via Array.Sort comparator).** Both shipped at wall-clock-neutral against the sequential baseline at Reference 100 M (524 s parallel vs 512 s sequential; sort-insert similarly neutral). Phase 5.2 dotnet-trace + iostat investigation (`docs/validations/adr-030-phase52-trace-2026-04-21.md`) revealed that wall-clock equality was hiding a structural cost shift: 1.7.37 had 453 s `GC.RunFinalizers` + 552 s `Monitor.Enter_Slowpath` that 1.7.34 did not. The architectural goal — sequential I/O via sort-insert — was right; the implementations (broadcast channel; comparator-sort + 3.2 GB monolithic buffer) traded compute for overhead. Reverts retired ~600 lines from `QuadStore` plus the `BroadcastChannel.cs` file. ADR-032 (radix external sort) replaced both, preserving the architectural goal without the implementation cost. (`5cf5d90`, `fb5f02f`, `625bd68`)

## [1.7.37] - 2026-04-21

### Added
- **ADR-030 Phase 3: sort-insert fast path for Reference GPOS rebuild.** GPOS rebuild scans `_gspoReference`, materializes a permuted `ReferenceKey[]`, calls `Array.Sort` with a comparator, then `AppendSorted` drains in sequential order. Wall-clock 100 M neutral against sequential baseline; Phase 5.2 trace later identified the comparator-sort + 3.2 GB monolithic buffer as the hidden cost driver. **Reverted** in 1.7.38; concept right (sort-insert), implementation wrong (comparator-sort). The radix external-sort path in ADR-032 Phase 3 is the production version. `docs/validations/adr-030-phase3-sort-insert-2026-04-21.md`. (`e29cc03`)

## [1.7.36] - 2026-04-21

### Added
- **ADR-030 Phase 2: parallel rebuild via broadcast channel.** GPOS and trigram rebuild run concurrently against a shared `_gspoReference` scan, broadcasting each `ReferenceKey` to both consumers via a custom `BroadcastChannel<T>` with single-producer / multiple-consumer semantics, bounded queue, and back-pressure. Wall-clock 100 M Reference rebuild neutral against sequential baseline (524 s vs 512 s). Phase 5.2 trace later showed Monitor.Enter_Slowpath dominating (~552 s) — the bounded-queue lock was the bottleneck, not the rebuild work itself. **Reverted** in 1.7.38. ADR-032 sequential-radix replaces this approach. `docs/validations/adr-030-phase2-parallel-rebuild-2026-04-21.md`. (`f320251`)

## [1.7.35] - 2026-04-21

### Fixed
- **Metrics single-writer contract pinned by concurrency test.** `JsonlMetricsListener` previously held its `StreamWriter` without coordination — under a mix of `LoadProgress` (per-chunk) and `RebuildProgress` (per-sub-phase) emissions, two threads writing simultaneously could interleave bytes and produce malformed JSONL. Fix wraps writes in a single `lock` per listener instance and adds a regression test that fires N concurrent emitters and asserts every line round-trips through `JsonDocument.Parse`. (`c9f5c41`)

## [1.7.34] - 2026-04-21

### Changed
- **ADR-030 Decision 5: Reference bulk-load refactored to GSPO-only inline + rebuild.** The 2026-04-20 Reference gradient (`docs/validations/adr-029-reference-gradient-2026-04-20.md`) measured Reference bulk rate collapsing from 210 K triples/sec at 1 M to 31 K/sec at 100 M — caused by `AddCurrentBatched` writing to two B+Trees in different sort orders per triple (GSPO and GPOS), thrashing the page cache once the working set passed RAM. Decision 5 amends ADR-030 to make the bulk/rebuild split profile-invariant: any profile with ≥2 indexes must split primary-inline from secondaries-via-rebuild. Reference now writes only `_gspoReference` during bulk; `RebuildSecondaryIndexes` populates `_gposReference` and trigram from a GSPO scan. CLI pipeline (`bulk-load → rebuild-indexes`) unchanged from the user's perspective. Reference 100 M end-to-end **4.7× faster wall-clock**, **20× faster bulk** alone (`docs/validations/adr-030-decision5-reference-refactor-2026-04-21.md`). (`be91cb2`, `ebde103`)

## [1.7.33] - 2026-04-21

### Fixed
- **`JsonlMetricsListener.AutoFlush=true`.** Without `AutoFlush`, JSONL records sat in the `StreamWriter` buffer until close; if the process crashed mid-run (or was killed by an out-of-memory signal during a heavy bulk-load), the most recent ~minutes of metrics were lost. `AutoFlush=true` makes every emit hit the OS buffer immediately — durable enough for diagnostic purposes, with negligible throughput impact at the chunk-flush emission cadence. (`bb54404`)

## [1.7.32] - 2026-04-21

### Fixed
- **ADR-031 Pieces 1+2: Dispose runtime collapsed from 14 minutes to 0.84 s on read-only sessions.** Phase 5.2 dispose profile (`docs/validations/dispose-profile-2026-04-20.md`) attributed the 14-minute Dispose at 1 B Cognitive to `CollectPredicateStatistics` running unconditionally inside `CheckpointInternal`. The work is meaningful only when statistics-relevant state has actually changed since the last checkpoint — a read-only session has nothing to collect. Piece 1 introduces a `_mutationsSinceCheckpoint` counter incremented by every mutation path (`Add`, `Delete`, batched variants, `Clear`, etc.). Piece 2 makes `CheckpointInternal` skip `CollectPredicateStatistics` when the counter is zero, which is the read-only-session case. 1 B Cognitive Dispose **14 min → 0.84 s** validated (`docs/validations/adr-031-dispose-gate-2026-04-21.md`). Cognitive write sessions still pay the full statistics cost. (`a918b80`, `3fda0d5`)

## [1.7.31] - 2026-04-21

### Added
- **ADR-030 Phase 1: measurement infrastructure for the Reference rebuild path.** Adds `JsonlMetricsListener` (the prototype that ADR-035 Phase 7a later subsumes) wired through the rebuild loop to emit per-sub-phase progress events. Also adds the validation harness pattern of separate JSONL files for separate runs (`docs/validations/<date>-<scope>.jsonl`). The infrastructure decision was an explicit gate on the parallel-rebuild and sort-insert work that follows: no Phase 2/3 shipping without the ability to measure what they cost. (`9052c37`)

---



## [1.7.30] - 2026-04-20

### Added
- **SPARQL queries route through Reference profile.** `QuadStore.Query` dispatches on `schema.Profile`: Reference + `AsOf` flows through new `QueryReferenceCurrent` (resolves atom IDs with wildcard semantics, picks `GSPO` vs `GPOS`, wraps the `ReferenceQuadEnumerator` in a `TemporalResultEnumerator` running in Reference mode). `TemporalResultEnumerator` augmented with an `_isReference` flag; `MoveNext`/`Current` branch accordingly; Reference rows synthesize temporal fields (`ValidFrom=MinValue`, `ValidTo=MaxValue`, `TransactionTime=MinValue`, `IsDeleted=false`) so downstream SPARQL code reads them as "always current, never deleted." The explicit time-travel methods (`QueryAsOf`, `QueryEvolution`, `TimeTravelTo`, `QueryChanges`) keep their `RequireTemporalProfile` guards — non-temporal profiles reject them at the API boundary. Trigram-candidate filtering carries through: `QueryCurrentWithCandidates` dispatches too. 7 new SPARQL-against-Reference tests (predicate-bound GPOS path, subject-bound GSPO path, `COUNT(*)`, ASK both cases, two-pattern join, reopen persistence). Session 6. Closes ADR-029 Phase 2 of the production-hardening roadmap functionally — Reference stores are now create-, load-, and query-capable through the standard CLI and API surfaces. (b3e2964)

## [1.7.29] - 2026-04-20

### Added
- **Reference-profile bulk-load works through the standard `RdfEngine.LoadStreamingAsync` path.** The batch API (`BeginBatch`/`AddBatched`/`AddCurrentBatched`/`CommitBatch`/`RollbackBatch`) now dispatches on `schema.Profile` per ADR-029 Decision 7 ("bulk-load path or equivalent programmatic interface is allowed against Reference"). Cognitive/Graph keep today's WAL-backed transactional semantics. Reference gets a direct path: no WAL, no batch transaction id, a single `_referenceBulkActive` flag enforces the "must be inside BeginBatch" contract; each `AddCurrentBatched` interns atoms and writes directly to both `_gspoReference` and `_gposReference`, plus trigram for literal objects. `CommitBatch` flushes; `RollbackBatch` releases the lock (per ADR-026 a failed Reference bulk-load means "delete the store and retry" — no WAL to rewind). Single-triple `Add`/`Delete`/`DeleteBatched` remain rejected for Reference — those are session-API per-triple writes that Decision 7 keeps immutable. `RebuildSecondaryIndexes` is a silent no-op for Reference; constructor skips the `PrimaryOnly` transition for Reference bulk opens. Common CLI pipeline (`bulk-load → rebuild-indexes`) now works uniformly across profiles. 5 new end-to-end tests through `RdfEngine` (NTriples, NQuads with named graphs, dedup by RDF uniqueness invariant, persistence across reopen, rebuild-after-load pipeline). Session 5. (5423027)

### Known issues
- **Inline secondary-index writes collapse throughput as the working set grows past RAM.** The 2026-04-20 Reference gradient (see `docs/validations/adr-029-reference-gradient-2026-04-20.md`) measured Reference bulk rate declining from 210 K triples/sec at 1 M to 31 K/sec at 100 M. Cause: `AddCurrentBatched` writes to two B+Trees in different sort orders per triple, thrashing the page cache. ADR-030 Decision 5 (2026-04-20 amendment, commit `e4b9b1b`) makes the bulk/rebuild split profile-invariant and specifies the Reference refactor — bulk writes only `_gspoReference` inline, `RebuildSecondaryIndexes` populates `_gposReference` and trigram from a GSPO scan. Refactor ships with ADR-030 Phase 3 alongside parallel rebuild and sort-insert.

## [1.7.28] - 2026-04-20

### Added
- **ADR-029 Phase 2d: QuadStore dispatches on `schema.Profile`.** Constructor branches to build the right index family — Cognitive/Graph produce four `TemporalQuadIndex` instances plus a WAL, Reference produces two `ReferenceQuadIndex` instances with no WAL (bulk-load durability is provided by `FlushToDisk` at load completion per ADR-026), Minimal throws `NotSupportedException` with an ADR pointer (accepted for schema write but QuadStore dispatch deferred). The four temporal-index fields become nullable; two nullable reference fields sit alongside. Two `[MemberNotNull]` guard helpers (`RequireWriteCapableProfile`, `RequireTemporalProfile`) thread the nullability through every call site without runtime cost; each public session-API mutation and each public temporal-query method calls its guard at the top. Reference callers raise `ProfileCapabilityException` (new type in Mercury.Abstractions) with a clear message rather than silent `NullReferenceException`. `FlushToDisk`, `Clear`, `Dispose`, `GetStatistics`, `GetWalStatistics`, `CheckpointInternal`, `CheckpointIfNeeded` are now profile-agnostic at the API level — each null-checks the fields it touches. `Recover` runs only when a WAL exists.
- **CLI `--profile <name>` flag** (case-insensitive). Reaches `StorageOptions.Profile`; honored only for brand-new stores, existing stores ignore the caller's preference in favor of the persisted `store-schema.json`. Startup banner prints the active profile when a store is opened for load/rebuild.
- 12 new `QuadStoreProfileDispatchTests`: Reference open + schema persistence, session-API / temporal-query rejection with the right exception type and message, Dispose safety without a WAL, reopen preserves profile, Minimal raises `NotSupportedException`, Cognitive default unchanged. Session 4. (86a8d91)

## [1.7.27] - 2026-04-20

### Added
- **ADR-029 Phase 2c: `ReferenceQuadIndex`.** Parallel B+Tree implementation to `TemporalQuadIndex`, aligned with ADR-029 Decision 3: 32-byte keys carrying only atom IDs — graph, primary, secondary, tertiary — no temporal dimension, no per-entry versioning, no soft-delete metadata. Uniqueness enforcement at insert per ADR-029 Decision 7 — an exact `(G, S, P, O)` match is a silent no-op. The two temporal cases (full-key duplicate, far-future-"currently valid" duplicate) that `TemporalQuadIndex` distinguishes collapse into one rule here because Reference has no temporal dimension for them to differ on — "RDF is a set of triples" is the whole invariant. Page layout is asymmetric: 32 B leaf entries (key only) with degree 511, 40 B internal entries (key + right-child pointer) with degree 408. Page header is 32 B; its `NextLeafOrLeftmostChild` slot is overloaded — next-leaf link on leaf pages, leftmost-child pointer on internal pages. A distinct magic number (`REFERENN`) in the file header so an attempt to open a Cognitive `.tdb` as a Reference index fails at `LoadMetadata` rather than silently misreading records. 13 new `ReferenceQuadIndexTests` cover basic add/query, uniqueness at both `Add` and `AddRaw` paths, cross-graph non-duplication, wildcard queries including the `-2` "graph unresolved" sentinel, bulk insert forcing leaf splits, Dispose/reopen persistence, rejection of a wrong-magic file. Session 3. No wiring into QuadStore yet — profile dispatch was Session 4. (3b8acac)

## [1.7.26] - 2026-04-20

### Changed
- **ADR-029 Phase 2a/2b: rename `QuadIndex` → `TemporalQuadIndex`, extract `IQuadIndex` interface.** Mechanical rename, behavior-preserving. The type that encodes bitemporal semantics, versioning, and soft-delete metadata now wears the name that describes what it actually is — so a parallel `ReferenceQuadIndex` with the 32-byte key layout can land alongside it in a later commit without either class being misnamed for its schema. File rename tracked as git-rename (98 % / 95 % similarity) so blame and history stay intact. `IQuadIndex` extracts only what `QuadStore` already invokes polymorphically across all four of its index fields today: `QuadCount`, `Flush`, `Clear`, `Dispose`. Temporal-specific methods (`QueryAsOf`, `QueryHistory`, `AddCurrent`, `AddHistorical`, `QueryRange`, `DeleteHistorical`) stay on the concrete `TemporalQuadIndex` — the interface grows in a later session when the second concrete implementation surfaces what is genuinely shared. `QuadStore` keeps its four fields typed as `TemporalQuadIndex` concretely in this commit; the profile-dispatch that switches index families based on `store.Schema.Profile` is a later change. Session 2. (724fb72)

## [1.7.25] - 2026-04-20

### Added
- **ADR-029 Phase 1: store-schema.json foundation.** New `StoreProfile` enum (Cognitive, Graph, Reference, Minimal) and `StoreSchema` record in `Mercury.Abstractions`. Schema carries the profile plus the capability flags it implies — `HasGraph`, `HasTemporal`, `HasVersioning` — and a `KeyLayoutVersion` discriminator for future incompatible schema evolutions. `ForProfile` builds the canonical shape per the ADR-029 matrix so callers never hand-assemble a schema for a known profile. Canonical JSON round-trip with byte-stable output (fields emitted in a fixed order so two stores with the same schema produce byte-identical files). `StorageOptions.Profile` property defaulting to Cognitive (ADR-029 Decision 6: opt-in, not opt-out). `QuadStore` constructor resolves the schema at open time — persisted `store-schema.json` wins when present, legacy stores (`gspo.tdb` exists but no schema file) get backfilled as Cognitive, brand-new stores write a schema matching `options.Profile`. Schema exposed on `QuadStore.Schema` for downstream consumers. Malformed schema, unknown profile name, or a `KeyLayoutVersion` higher than this build supports all raise `InvalidStoreSchemaException` at open — no silent degradation. 21 new `StoreSchemaTests` cover the canonical profile matrix, JSON round-trip, every failure mode, file I/O, and three QuadStore integration cases (brand-new, legacy-backfill, reopen-honors-persisted, corrupted-file-rejected). Session 1. (a48e5aa)

## [1.7.24] - 2026-04-20

### Added
- **ADR-028 Stage 1: AtomStore rehash-on-grow.** `EnsureHashCapacity` builds `.atomidx.new` at 2× buckets, re-inserts every live entry using stored per-bucket hashes (no recompute, no data-file reads), fsyncs, then two-step atomic rename to swap files. Runs under the QuadStore writer lock per ADR-020 — no concurrent reader contention possible. Load-factor trigger at 75 % in `InsertAtomUtf8` recomputes the target bucket after rehash. `ReconcileIndexFileState` in the `AtomStore` constructor recovers the three interrupted-rehash states per ADR-028 §4c (prefer pre-rehash state when swap was in-flight): canonical present → delete any `.new`/`.old` orphans; canonical missing with `.old` → discard `.new`, promote `.old`; canonical missing with only `.new` → salvage. Runs before the index `FileStream` is opened so renames are unpinned. 6 new rehash tests: forced rehash at 10 K atoms, persistence across reopen with hash table size derived from file length, each orphan scenario. (f369ccf)
- **`StorageOptions.ForceAtomHashCapacity` knob and `MERCURY_ATOM_HASH_INITIAL_CAPACITY` env var** let the caller honor `AtomHashTableInitialCapacity` exactly even in bulk mode — bypasses the 256 M-bucket floor that `BulkMode` normally applies. Used by ADR-028 Stage 2 validation to exercise rehash-on-grow under bulk load. Production bulk loads leave it unset. Mercury.Cli reads the env var and, when set, builds `StorageOptions` with the override and `ForceAtomHashCapacity=true`. (bf84a4b)

### Validated
- **Stage 2 gradient at 1 M / 10 M / 100 M triples.** `MERCURY_ATOM_HASH_INITIAL_CAPACITY=16384` forces the rehash path to fire ~8 / ~11 / ~14 times across the gradient. Predicate-bound `SELECT (COUNT(*) AS ?n) WHERE { ?s <http://schema.org/about> ?o }` returns exact-match row counts (53,561 / 439,703 / 3,212,485) to the 2026-04-19 baseline at every scale, confirming rehash preserves every `(string → atomId)` mapping through every doubling. 100 M crosses past the 58 M Bug-5 ceiling cleanly (no overflow, no probe-depth degradation). Full details in `docs/validations/adr-028-rehash-gradient-2026-04-20.md`. ADR-028 stays Accepted pending Stage 3 (full 21.3 B); Stage 3 is blocked on ADR-029 Reference profile (14 TB Cognitive projection doesn't fit 8 TB disk).

## [1.7.23] - 2026-04-20

### Added
- **CLI `--limit <N>` flag for capped loads and converts.** Replaces the NT-only `head -n N` slice trick — works uniformly for Turtle and any other format where line-cut is not valid. Counts store-observable triples on `--load` / `--bulk-load`, emitted triples on `--convert`. Per-invocation, not a total store cap. Implemented via `CancellationTokenSource` in `RdfEngine` paths (`LoadFileAsync`, `LoadStreamingAsync`, `ConvertAsync`). Gate-before-add ensures exactly N triples land in the store; parser stops at next await once cancelled. 7 new tests covering exact-N, zero, over-source, null-default, Turtle format, file path API, and convert path. (a52fa24)

## [1.7.22] - 2026-04-19

### Fixed
- **`RebuildSecondaryIndexes` was ~25× slower than `--bulk-load` because `QuadIndex.SaveMetadata` msync ran per page allocation during rebuild.** The 1.7.15 defer-msync fix only applied when the index was opened in `BulkMode` (construction-time flag). Rebuild runs against a cognitive-mode-opened store, so every page split during GPOS/GOSP/TGSP construction triggered a full-region msync of the 256 GB sparse mmap. A 1 M rebuild didn't complete in 10 min. Fix: split the conflated `_bulkMode` flag in `QuadIndex` into (a) a construction-time decision that still pre-sizes the mmap for bulk loads, and (b) a runtime `_deferMsync` field with an `internal SetDeferMsync(bool)` method. `QuadStore.RebuildIndex` enables deferral around the rebuild loop, calls `Flush()` once at the end, then disables it. Same durability contract as the bulk-load path (single msync per rebuild phase). Measured: 1 M rebuild 2.9 s, 10 M rebuild 42 s, 100 M rebuild 11 m 35 s — same ~1.5× scaling factor as bulk load.
- **`TrigramIndex.AppendToPostingList` dereferenced a stale pointer after the posting-list mmap was remapped.** When a posting list exceeded its inline capacity, `AppendToPostingList` computed `atomsPtr = _postingPtr + offset + …` *before* calling `EnsurePostingCapacity`, which can grow the file and atomically swap `_postingPtr` to a new mmap. The loop that copies old entries into the newly-allocated larger list then read from the stale pointer, hitting the previous (now unmapped) region — `System.AccessViolationException` at 10 M rebuild. Fix: recompute `atomsPtr` after `EnsurePostingCapacity` returns. Same class of bug as the ADR-020 remap-pointer invariants for `AtomStore`, just in a code path that predated that guidance.
- **`TrigramIndex.EnsurePostingCapacity` created the new mmap before extending the file.** Writes past the old file length into the newly-mapped-but-not-yet-extended region hit unmapped pages — same class as 1.7.12 Bug 4 (`QuadIndex` mmap didn't grow with the file). Fix: `SetLength` → map → swap → unmap old (the order ADR-020 §4 requires). Discovered together with the stale-pointer bug above during the 10 M rebuild gradient.

## [1.7.19] - 2026-04-19

### Fixed
- **Revert 1.7.16 word-wise FNV — it caused hash clustering on the 1 B bulk load.** `AtomStore.InternUtf8` overflowed the 4096-probe cap at bucket 178,897,824 with the hash table at **11.93 % load factor** (~30.5 M atoms of 256 M buckets) during a 1 B Wikidata ingest, around 116.5 M triples in. Root cause: the 1.7.16 word-wise FNV processed 8 bytes per round, but FNV-1a's avalanche is per-byte — collapsing 8 rounds into 1 weakened bit distribution on strings that share 8-byte prefixes (e.g., `<…entity/Q1000001>`, `<…entity/Q1000002>`), producing correlated hash trajectories for families of Wikidata entity IRIs. The 100 M slice didn't contain enough such atoms to trigger it; the 1 B slice did. Reverted `ComputeHashUtf8` to byte-at-a-time FNV-1a, which has known-good distribution. Gives back the ~12 % throughput win from 1.7.16 — correctness first. A faster hash with proper per-word mixing (xxHash64-style rounds) is deferred until we have a distribution-quality regression harness to verify it against adversarial Wikidata patterns.

## [1.7.18] - 2026-04-19

### Fixed
- **SPARQL `SELECT (COUNT(*) AS ?n)` and similar aggregate-only projections now surface the alias.** `SparqlEngine.ExecuteSelect` built its `projectedNames` array from `SelectClause.ProjectedVariableCount` only, ignoring the separate `AggregateCount` list the parser maintains for expressions like `(COUNT(*) AS ?n)`. A query whose only projection was an aggregate produced `Variables = []`, which the formatter rendered as `(no variables selected)` even though the executor correctly computed the value and bound it to `?n`. Discovered while sanity-checking a 10 M bulk load via `:count` in the REPL — the REPL reported `Count: 0` against a store that actually held 9,993,790 triples. Fix: after populating projected variables in the original order, append aggregate aliases (non-empty `AliasLength`) to `projectedNames`. The executor bindings already carried `?n`; only the projection list was wrong. `SELECT *` unaffected. Mixed shapes like `SELECT ?g (COUNT(*) AS ?n) WHERE {} GROUP BY ?g` also now surface `?n`. Regression test added.

## [1.7.17] - 2026-04-19

### Changed
- **Removed `Console.IsInputRedirected` auto-detect from `--no-repl`.** The 1.7.14 auto-detect was too clever — it broke legitimate REPL scripting like `echo ":stats" | mercury --store foo` or `cat queries.sparql | mercury`, silently exiting with no output instead of processing the piped commands. The REPL already handles piped stdin correctly: `StreamReader.ReadLine()` returns null on EOF and the loop exits. The actual motivating case (Rider's profiler keeping stdin open with no data) is now handled by passing `--no-repl` explicitly. Piped stdin with EOF works out of the box again. Explicit opt-out, no magic.

## [1.7.16] - 2026-04-19

### Performance
- **Bulk load 10 M: +12 % throughput (243 K → 272 K triples/sec).** `AtomStore.ComputeHashUtf8` was a byte-at-a-time FNV-1a loop; release profiling after the 1.7.15 SaveMetadata fix showed it at ~7 % of total time, dominated by the existing-atom probe path (each lookup pays one hash computation). Word-wise variant uses the same FNV-1a constants but processes 8 bytes per iteration via `BinaryPrimitives.ReadUInt64LittleEndian`, with a byte-wise tail for the last 0-7 bytes. `ComputeHash(ReadOnlySpan<char>)` reinterprets the chars as bytes and reuses the UTF-8 path. Hashes are recomputed on every lookup (never persisted across versions), so swapping the hash function is safe. BCL-only — no `System.IO.Hashing` dependency.

## [1.7.15] - 2026-04-18

### Performance
- **Bulk load 10 M: +275 % throughput (64.7 K → 243 K triples/sec).** `QuadIndex.SaveMetadata` unconditionally called `_accessor.Flush()` on every invocation — and on macOS that's an msync of the *entire* 256 GB sparse-mmap region, not a single metadata page. Under bulk load, `AllocatePage` calls `SaveMetadata` per new B+Tree page, so the load was issuing thousands of whole-region msyncs. dotTrace sampling reported it at 1.56 % of profile time — a severe under-count because sampling measures wall-clock hits, not the kernel-time amplification of a blocking msync stalling the whole pipeline. Fix: same shape as the 1.7.9 `FlushPage` fix (Bug 1). In bulk mode `SaveMetadata` does the mmap writes (no syscall) and returns; the single `Flush()` at `QuadStore.FlushToDisk()` covers durability for every metadata update made during the load. Cognitive mode unchanged — per-update durability preserved.

## [1.7.14] - 2026-04-18

### Added
- **CLI: `--no-repl` flag and auto-detection of non-TTY stdin.** `mercury --bulk-load file.nt` used to always drop into the REPL after the load — which blocks forever in `read(stdin)` under profilers, CI, child-process launches, or anything else that doesn't have a terminal. Now: if stdin is redirected (pipe, file, `/dev/null`), or `--no-repl` is passed, the CLI exits after the load completes. TTY stdin still drops into the REPL as documented. Discovered when the first dotTrace run wedged because the profiler's stdin isn't a TTY.

### Fixed
- **SPARQL parser: prefixed-name datatype before `;` in INSERT DATA.** `ParseTermForUpdate` only accepted `^^<full-iri>` and ignored `^^prefix:local`. A triple like `ex:s ex:date "2026-04-17"^^xsd:date ; ex:topic "first"` left the parser mid-literal, which misread the trailing `xsd:date ;` and either hung (default graph variant) or threw `Expected '}' but found ';'` (in-graph variant). Full-IRI datatypes were not affected. Legal per SPARQL 1.1 Update grammar but not exercised by the W3C sparql11-update conformance suite. Two regression tests landed yesterday pin this behavior; both pass now.

### Performance
- **Bulk load 10 M: +12 % throughput (57.7 K → 64.7 K triples/sec), GC heap −46 % (154 MB → 83 MB).** Four changes, all identified by dotTrace sampling on a release build:
  - *Atom IDs instead of strings through the batch buffer.* `QuadStore.AddBatched` was calling `AtomStore.GetAtomString` four times per triple to materialize IDs back into strings, buffering those strings, then having `QuadIndex.Add` re-intern them at commit. 40 M string allocations and 40 M redundant hash lookups per 10 M load. The buffer now holds `List<LogRecord>` (atom IDs already live in the record), and a new `ApplyToIndexesById` / `ApplyDeleteToIndexesById` pair routes IDs straight to `QuadIndex.AddRaw` / the new `DeleteRaw`. Removes 1.03 % of profile time in `GetAtomString`, 0.2 % in redundant intern, 0.86 % in `BulkMoveWithWriteBarrier` (string refs no longer tracked by GC). `Recover` and immediate-mode `Add`/`Delete` also switched to the ID path — fewer lookups, same semantics.
  - *Cache `DateTimeOffset.UtcNow` once per batch.* `AddBatched` was calling `UtcNow` per triple for the transaction-time column and `AddCurrentBatched` was calling it again for valid-from. Both now read `_batchTransactionTimeTicks` / `_batchCurrentFrom` captured in `BeginBatch`. Bitemporally equivalent (a batch is one moment) and removes 1.37 % of profile time.
  - *Stop fstat'ing the data file on every atom insert.* `AtomStore.EnsureDataCapacity` read `_dataFile.Length`, which on macOS is an `fstat()` syscall. Added a tracked `_dataCapacity` field updated in lock-step with `SetLength`. Saves 0.57 % of profile time.
  - *Stop fstat'ing the index file on every page allocation.* Same pattern in `QuadIndex.AllocatePage`. Added `_fileCapacity`. Saves 0.54 %.

## [1.7.13] - 2026-04-18

### Fixed
- **`AtomStore` hash table is no longer fixed at 16 M buckets.** The previous `HashTableSize` const (1 << 24) overflowed at ~15.5 M unique atoms (96.72 % load factor, 4096-probe limit). Crashed the 100 M bulk-load gradient at 58.3 M triples — which by then had exhausted 16 M buckets worth of unique entity IRIs, predicates, and literals. The const is now a per-instance `_hashTableSize` initialized from `StorageOptions.AtomHashTableInitialCapacity` (default 16 M, preserves cognitive behavior). Bulk mode bumps the table to 256 M buckets (8 GB sparse mmap), mirroring the `QuadIndex` 256 GB sparse-mmap pattern — physical disk usage tracks touched buckets, not virtual size. Existing stores reopen with their original layout because the bucket count is derived from the index file length. `Clear()` now zeroes in 1 GB chunks so bulk-mode tables don't overflow `Span`'s 2 GB limit. Option B (dynamic rehash-on-grow) stays on the roadmap; only relevant if a cognitive store ever approaches its configured ceiling.

## [1.7.12] - 2026-04-18

### Fixed (workaround)
- **Bulk-mode `QuadIndex` pre-sizes the mmap to 256 GB per index.** Previously the mmap was created at the initial file size (default 1 GB). When `AllocatePage` extended the file via `SetLength`, the existing mmap still covered only 1 GB — writes to pages past that boundary hit `AccessViolationException` in `SplitLeafPage`. Crashed during 100 M bulk-load gradient at 27.9 M triples (~150 K pages × 16 KB = 2.4 GB into a 1 GB mmap). This is a temporary workaround: macOS allocates 256 GB of virtual address space immediately but physical pages only on touch (sparse file), and the per-process VM ceiling (~64 TB) leaves room for full Wikidata at ~1.8 TB per index. Proper fix (mmap-grow via unmap + recreate, OR chunked mmap with stable per-chunk pointers) is a follow-up workstream — not required while this baseline is sufficient. Cognitive mode still uses the original 1 GB initial size; small stores stay small.

## [1.7.11] - 2026-04-18

### Fixed
- **N-Triples parser sliding-buffer lookahead.** Same class of bug as the Turtle parser fix in 1.7.4: `Peek` and `PeekAhead` did not refill the buffer when bytes lay past the current end. Worse, the original `Peek` had `return _endOfStream ? -1 : -1;` — a typo where the refill case was missing entirely (both branches return -1). Any literal larger than the 8 KB buffer hit "Unterminated string literal" prematurely. Discovered when the 100 M bulk-load gradient run crashed at line 27,515,974 of the Wikidata N-Triples slice — a 4,202-character MathML literal exceeded the buffer. Fix: looped self-refill via new `FillBufferSync` (mirror of `FillBufferAsync` using sync `_stream.Read`), same pattern as `TurtleStreamParser.Buffer.cs`. The N-Triples parser now handles arbitrarily long literals correctly, and slow-stream cases (Read returning small chunks) work via the loop.

## [1.7.10] - 2026-04-18

### Fixed
- **Bulk load no longer crashes during checkpoint with `AccessViolationException`.** `CheckpointIfNeeded` was running unconditionally during bulk load, calling `CollectPredicateStatistics` which scans the GPOS index. In bulk mode, GPOS receives no writes (only GSPO is populated; secondaries are deferred to `RebuildSecondaryIndexes`), so scanning an uninitialized B+Tree page walked into invalid memory. Crashed at ~20.8 M triples on the 100 M gradient run when WAL size triggered checkpoint. Fix: skip `CheckpointIfNeeded` entirely when `_bulkLoadMode` — bulk-load contract defers all durability to a single `FlushToDisk()` at load completion. (Defensive guards against scanning uninitialized indexes are a follow-up; this unblocks the gradient.)

## [1.7.9] - 2026-04-18

### Fixed
- **Bulk load no longer issues msync per page write.** `QuadIndex.FlushPage` was calling `MemoryMappedViewAccessor.Flush()` on every B+Tree page modification — that's `msync()` on macOS, and it flushes the **entire** mapped region (multi-GB), not a single page. With ~5 page writes per triple insert × 100 K triples per chunk, the bulk-load path was issuing 500 K full-region msyncs per chunk and pinning the SSD random-write IOPS at ~5,500/sec. This was the actual bottleneck (the 1.7.8 `FileOptions.WriteThrough` change was a no-op for the mmap write path). Now `FlushPage` is a no-op in bulk mode; `QuadIndex.Flush()` exposes the deferred msync; `QuadStore.FlushToDisk()` calls it on all four indexes at load completion alongside the WAL flush. Cognitive mode keeps per-page durability semantics. Expected throughput improvement: 10–100× — depends on how IOPS-bound the previous gradient was vs other costs (atom interning likely the next ceiling).

## [1.7.8] - 2026-04-18

### Fixed
- **`QuadIndex` honors `bulkMode` in its `FileStream` open options.** Previously opened with `FileOptions.WriteThrough` unconditionally; now branches the same way `WriteAheadLog` does. (Effect on the bulk-load hot path turned out to be minimal because writes go through the mmap accessor, not the FileStream — but the option mismatch was inconsistent with WAL design and worth correcting. The actual write-amplification bottleneck is fixed in 1.7.9.)

## [1.7.7] - 2026-04-17

### Fixed
- **`RdfEngine.ConvertAsync` now routes N-Triples output through `NTriplesStreamWriter`** — the convert fast-path previously wrote spans directly to a `StreamWriter`, bypassing the writer's `WriteLiteral` escape logic entirely. This made the 1.7.6 `WriteLiteral` fix dormant for the convert code path. Now the convert emits valid N-Triples end-to-end. Without this, `mercury --convert` kept producing invalid output even with 1.7.6 installed.

## [1.7.6] - 2026-04-17

### Fixed
- **N-Triples writer re-escapes unescaped quotes in literals** — `NTriplesStreamWriter.WriteLiteral` now determines the close-quote position by scanning backward from the suffix shape (`^^<...>` datatype, `@lang-tag`, or plain), rather than forward with backslash tracking. The Turtle parser unescapes `\"` to `"` in memory (the in-memory form is the logical value), so forward escape-tracking in the writer was unreliable once the escape information was lost. Symptom: any literal containing an unescaped quote in the in-memory representation — whose source Turtle used `\"` — was truncated at the first internal quote, producing invalid N-Triples. Discovered when the full Wikidata dump `latest-all.nt` (3.0 TB produced by 1.7.4 convert) failed the Mercury N-Triples parser at triple 2,718.
- **Round-trip regression tests added** — Turtle → N-Triples → parse round-trip for literals with escaped quotes, lang tags, datatypes, and internal backslashes. Closes the coverage gap where writers were never tested against their own readers in the "convert" combination. (`NTriplesStreamWriterTests.WriteTriple_*InternalQuotes*` and `RoundTrip_TurtleLiteralWithEscapedQuotes_ParsesBack`.)

## [1.7.5] - 2026-04-17

### Added
- **`--metrics-out <file>` flag** (mercury CLI) — appends JSONL records for `--convert`, `--load`/`--bulk-load`, and `--rebuild-indexes` operations. Each progress callback emits one record (denser than the throttled terminal display); each phase ends with a `*.summary` record. Captures triple counts, throughput (avg + recent), elapsed time, GC heap, working set, and free disk for benchmark artifacts and post-run analysis.

## [1.7.4] - 2026-04-17

### Fixed
- **Turtle parser sliding-buffer lookahead** — `PeekAhead` and `PeekUtf8CodePoint` now self-refill when the requested bytes lie past the current buffer end, looping until either enough bytes are present or the stream reaches EOF. Previously, multi-byte UTF-8 sequences and multi-character lookaheads (`@prefix`, `<<`, `"""`, `^^`) silently truncated when they straddled the buffer boundary, producing the cumulative "Expected '.' after triple" failure observed during Wikidata ingestion at line 12,741,234. Fixes the parser blocker tracked since 2026-04-06.
- **`PeekAhead` negative-offset guard** — added `pos < 0` check to prevent IndexOutOfRangeException in the triple-term parser's backward-lookahead path.

### Added
- **Boundary-differential test suite** (`ParserBoundaryDifferentialTests`) — 30 cases covering boundary positions for `@prefix`, `<<`, `"""`, multi-byte UTF-8, blank nodes, dot runs, and combined constructs under 1-byte-per-Read slow streams. Reproduces the Wikidata failure mode on synthetic ~5 KB inputs in milliseconds, eliminating the need for the 912 GB dataset to validate parser correctness.

## [1.7.3] - 2026-04-06

### Removed
- **Conditional breakpoint parameters** from `drhook_step_breakpoint` and `drhook_step_break_function` MCP tools — netcoredbg conditional breakpoints use the same func-eval path that deadlocks on macOS/ARM64. Underlying DAP plumbing preserved for future re-enablement.

## [1.7.2] - 2026-04-06

DrHook validation — diagnosed netcoredbg func-eval deadlock, removed broken tools, added integration tests and process metrics.

### Removed
- **`drhook_step_eval`** — netcoredbg's DAP evaluate request hangs indefinitely on macOS/ARM64. The func-eval machinery deadlocks; its internal 15s command timeout never fires. Diagnosed via file-based tracing in `DapClient.SendRequestAsync`. The DAP `context` parameter is irrelevant — netcoredbg ignores it.
- **Watch mode** (`drhook_step_watch_add/remove/list`) — depends on evaluate.

### Added
- **Process metrics in every step response** — OS-level (WorkingSet, PrivateBytes, ThreadCount) via `Process.GetProcessById` syscalls; managed-level (GC heap size, collection counts) via EventPipe `System.Runtime` counters. Deltas from previous capture included. No DAP eval needed.
- **11 integration tests** — exercise session lifecycle, stepping, variable inspection, breakpoint management, and conditional stopping against a live DAP session with pre-built VerifyTarget.
- **Conditional stopping patterns** — netcoredbg conditional breakpoints hang (same func-eval path). Two workarounds validated: (1) unconditional breakpoint inside code-level `if`; (2) `Debugger.Break()`.
- **VerifyTarget project** — pre-built .NET console app for integration tests (`tests/DrHook.Tests/Stepping/VerifyTarget/`).

### Fixed
- **`_sourceBreakpoints.Clear()` missing from `CleanupAsync`** — breakpoint registry was not fully reset between sessions.

### Changed
- **DRHOOK.md** — documents known limitations, conditional stopping workarounds, launch requirements.
- **ADR-005** — status changed to Superseded. ADR-002 amended with eval hang findings.

## [1.7.1] - 2026-04-05

### Fixed
- **Turtle parser BCP-47 language tags** — tags containing digits (e.g., `@be-tarask`) were rejected. Fixed character class in `LANGTAG` production to include digits per RFC 5646.

## [1.7.0] - 2026-04-05

Wikidata-scale ingestion pipeline — Mercury can now load the full Wikidata dump (16.6B triples, 912 GB Turtle) on a single machine.

### Added

#### Bulk Load Foundation (ADR-027 Phase 1)
- **WAL bulk mode** — `FileOptions.None` with 64 KB buffer bypasses OS write-through cache. 4.3x faster than `WriteThrough` per micro-benchmark (40.8M records/sec at 3.1 GB/sec).
- **`CommitBatchNoSync`** — WAL commit marker without fsync. Single `FlushToDisk()` at load completion.
- **`StorageOptions.BulkMode`** — GSPO-only indexing during bulk load, skip GPOS/GOSP/TGSP/trigram.

#### Streaming I/O (ADR-027 Phase 2)
- **`LoadFileAsync` rewritten** — streams directly from disk with chunked batch commits. No MemoryStream buffering. Decoupled parse-then-write: parser fills buffer (no lock), buffer flushed to store (lock only during materialization).
- **Compression-aware format detection** — `FromPathStrippingCompression` handles `.ttl.gz`, `.nt.bz2`, etc.
- **Transparent GZip decompression** — BCL `GZipStream`, no external dependencies.
- **`ConvertAsync`** — streaming parser-to-writer pipeline, no store. Pure throughput test for parser validation.
- **Progress reporting** — `LoadProgress` with triples/sec, GC heap, working set, interval rate.

#### Deferred Secondary Indexing (ADR-027 Phase 4)
- **`RebuildSecondaryIndexes`** — scans GSPO, populates GPOS/GOSP/TGSP with dimension remapping via `AddRaw` (raw atom-ID insertion, no re-interning). Trigram index rebuilt from object literals.
- **`StoreIndexState`** — persisted state metadata (`Ready`/`PrimaryOnly`/`Building:<index>`). Query planner falls back to GSPO when secondaries unavailable.

#### CLI Convergence (ADR-027 Phase 5)
- **`--store <name>`** — named stores via `MercuryPaths` (e.g., `--store wikidata`)
- **`--bulk-load <file>`** — bulk load with deferred indexing
- **`--load <file>`** — standard load at startup
- **`--convert <in> <out>`** — streaming format conversion (no store, exits after)
- **`--rebuild-indexes`** — build secondary indexes from GSPO
- **`--min-free-space <GB>`** — disk space safeguard (default: 100 GB for bulk loads)
- **REPL commands** — `:load [--bulk] <file>`, `:convert <in> <out>`, `:rebuild-indexes`

#### Runtime Diagnostics
- **Startup diagnostics** — store path, index state, mode, free disk space, min threshold
- **Progress display** — every 10 seconds: elapsed (h:m:s), triples, avg rate, recent rate, GC heap, RSS
- **Completion summary** — triples, elapsed, avg rate, GC heap, working set, free disk remaining

### Fixed

- **Turtle parser buffer boundary bug** — `Peek()` returned `-1` when the input buffer was exhausted mid-statement, even when more data existed in the stream. Fix: `FillBufferSync()` shifts remaining data left and reads more, synchronously. The buffer slides through the stream at any fixed size — 32 bytes parses the same as 8 KB. No dynamic buffer growth needed.
- **FHIR ontology** (88,428 triples, statements up to 3,965 lines) now loads successfully.
- **100 KB IRI and 500 KB literal** — previously documented as parser buffer limitations. Eliminated by the sliding buffer fix.

### Added (Documentation)
- **DRHOOK.md** — DrHook debugging methodology: when to observe, how to set breakpoints, workflow examples.

## [1.6.1] - 2026-03-30

Closes the test debugging gap — DrHook can now debug .NET test code through `dotnet test`.

### Added

- **`drhook_step_test` MCP tool** — debug .NET test methods end-to-end. Launches `dotnet test` with `VSTEST_HOST_DEBUG=1`, parses the testhost PID from stdout, attaches netcoredbg to the child process, sets breakpoints, and continues to the first hit. Same technique VS Code uses. Test code was the last unreachable target for DrHook stepping.

### Fixed

- **Test debugging gap** — previously documented as a known limitation ("dotnet test spawns a child process that the debugger cannot follow"). The limitation was in the approach (launching under debugger), not in the tooling. Hybrid launch-then-attach solves it.

## [1.6.0] - 2026-03-30

DrHook breakpoint registry, expression evaluation, and environment variable support.

### Added

#### DrHook — Breakpoint Registry (ADR-001)
- **Breakpoint registry** in `SteppingSessionManager` — tracks source, function, and exception breakpoints. Every mutation syncs the full set to DAP, eliminating silent set-and-replace behavior.
- **`drhook_step_breakpoint_remove`** — remove a specific source, function, or exception breakpoint
- **`drhook_step_breakpoint_list`** — list all active breakpoints with file, line, condition, and type
- **`drhook_step_breakpoint_clear`** — clear all breakpoints or by category (source/function/exception)
- **Multi-breakpoint DapClient overloads** — `SetBreakpointsAsync` and `SetFunctionBreakpointsAsync` accept lists
- **Registry seeding** — initial breakpoints from `LaunchAsync`/`RunAsync` seed the registry

#### DrHook — Expression Evaluation (ADR-002)
- **`drhook_step_eval` MCP tool** — evaluate C# expressions in the current stack frame via DAP `evaluate`. Supports property access, indexing, method calls, arithmetic, boolean logic. More targeted than `drhook_step_vars`.
- **`DapClient.EvaluateAsync`** — sends DAP `evaluate` request with frame context
- **Structured error returns** — failed evaluations return JSON with error message, not exceptions. The agent learns from what doesn't work.

#### DrHook — Environment Variables
- **`drhook_step_run` env support** — pass environment variables as `KEY=VALUE` strings to the launched process via DAP `launch` env field

### Changed

- **Tool descriptions updated** — breakpoint tools now say "Add" instead of "Set", removed "WARNING: set-and-replace" notes
- **`drhook_step_launch` description** — recommends `drhook_step_run` or `drhook_step_test` when possible

### Validated

- **ADR-004 final criterion** — netcoredbg `launch` does not follow `dotnet test` child processes. Confirmed empirically: testhost spawned via vstest socket protocol, breakpoint in test code never hit. Workaround validated: prebuilt file-based apps via `dotnet exec`.
- **All four DrHook ADRs accepted** — ADR-001, ADR-002, ADR-003, ADR-004

## [1.5.1] - 2026-03-29

DrHook process-owning stepping and DAP robustness — validated via ad-hoc Sky Omega MVP.

### Added

#### DrHook — Process-Owning Stepping (ADR-004)
- **`drhook_step_run` MCP tool** — launches a .NET executable under debugger control via DAP `launch` with `stopAtEntry`. Eliminates race conditions and MCP timeout issues that made `step_launch` (attach mode) impractical for AI agents. DrHook owns the target process lifecycle.
- **`DapClient.LaunchTargetAsync`** — sends DAP `launch` request with `program`, `args`, `cwd`, `stopAtEntry` parameters
- **Process lifecycle ownership** — `SteppingSessionManager` tracks `_ownsProcess` flag; launch mode terminates debuggee on disconnect, attach mode preserves it
- **ADR-004** — documents design, unknowns, and 5/6 verified success criteria

### Fixed

- **DAP byte framing for non-ASCII** — `Content-Length` is byte count but `DapClient` read chars via `StreamReader`. Non-ASCII characters (Swedish å, ö in type names, paths) caused byte/char misalignment, corrupting the DAP message stream. Fix: read raw bytes from `BaseStream`, decode UTF-8. Header parsing moved to byte-level to avoid `StreamReader` internal buffering. Bug was masked in DrHook.Poc because SteppingHost used ASCII-only code.

### Changed

- **CLAUDE.md** reduced from 879 to 271 lines (69%) — architecture details, SPARQL reference, and production hardening extracted to `docs/architecture/technical/`
- **README.md** documentation guide updated with link to Kjell Silverstein poetry collection

### Documentation

- **`docs/architecture/technical/mercury-internals.md`** — storage, durability, concurrency, zero-GC patterns
- **`docs/architecture/technical/sparql-reference.md`** — features, operators, formats, temporal extensions
- **`docs/architecture/technical/production-hardening.md`** — benchmarks, NCrunch, cross-process coordination
- **`docs/poetry/kjell-silverstein-collected.md`** — Sky Omega explained without a single line of code

---

## [1.5.0] - 2026-03-23

DrHook runtime observation substrate — Sky Omega's second MCP server.

### Added

#### DrHook — Runtime Observation Substrate (ADR-004)
- **DrHook core library** — .NET runtime inspection with two observation layers:
  - **EventPipe observation** — passive profiling (thread sampling, GC events, exception tracing, contention detection) with structured anomaly detection
  - **DAP stepping** — controlled execution via Debug Adapter Protocol (breakpoints, step-through, variable inspection) using netcoredbg
- **DrHook MCP server** (`drhook-mcp`) — 13 MCP tools exposing observation and stepping to AI coding agents, packaged as .NET global tool
- **Hypothesis-driven inspection** — every observation requires a stated hypothesis, forcing epistemic discipline (what do you expect vs what do you see)
- **Code version anchoring** — assembly version captured with every observation to prevent bitemporal desync
- **Signal summarization** — EventPipe output collapsed to structured summaries with anomaly flags (HOTSPOT, GC_PRESSURE, CONTENTION, EXCEPTIONS, IDLE)
- **File-based inspection target** (`examples/drhook-target.cs`) — five scenarios for testing DrHook capabilities
- **16 unit tests** across ProcessAttacher, DapClient, NetCoreDbgLocator, and SteppingSessionManager

### Changed
- **Mercury MCP server version** now reads from assembly attribute instead of hardcoded string
- **Directory.Build.props** Product name updated from "Sky Omega Mercury" to "Sky Omega"
- **install-tools.sh/.ps1** updated to include `drhook-mcp` in global tool installation
- **.mcp.json** updated with DrHook dev-time server configuration

---

## [1.4.0] - 2026-03-22

Transactional integrity and trigram read path — two major architectural advances.

### Added

#### WAL v2 — Transactional Integrity (ADR-023)
- **Transaction boundaries** — `BeginTx`/`CommitTx` markers in WAL enable crash-safe batch semantics; recovery replays only committed transactions
- **Deferred materialization** — batched writes buffer in memory, apply to indexes only at `CommitBatch()`; `RollbackBatch()` discards buffer without touching indexes
- **Per-write transaction time** — each write generates `DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()` stored in WAL and indexes; preserved through crash recovery
- **80-byte WAL v2 record** — includes `GraphId`, `TransactionTimeTicks`, and transaction markers
- **Replay idempotence** — WAL recovery is safe to re-run; already-applied records are skipped

#### Trigram Read Path (ADR-024)
- **Scan-level pre-filtering for `text:match`** — `MultiPatternScan` restricts enumerator to candidate object atoms from the trigram index, reducing full-text search from O(N) to O(k × log N)
- **Selectivity-based fallback** — candidate sets exceeding 10,000 atoms revert to brute-force scan to avoid index overhead on low-selectivity queries

### Fixed

- **`text:match` culture dependency** — switched to `OrdinalIgnoreCase` per ADR-014, fixing locale-sensitive matching on Swedish characters (å, ä, ö)

---

## [1.3.12] - 2026-03-21

Full-text search is now unconditional — the trigram index is always created.

### Removed

- **`EnableFullTextSearch` option** — `StorageOptions.EnableFullTextSearch` property removed; every `QuadStore` now unconditionally creates a `TrigramIndex`

---

## [1.3.11] - 2026-03-20

Full-text search enabled by default — LLMs can now discover and use `text:match` out of the box.

### Changed

- **`EnableFullTextSearch` defaults to `true`** — trigram index is now built automatically for all new stores; previously required explicit opt-in via `StorageOptions`
- **`mercury_query` MCP tool description** — now advertises `text:match(?var, "term")` for case-insensitive full-text search, making it discoverable by LLMs

---

## [1.3.10] - 2026-03-17

Exclusive store lock and `mercury_version` MCP tool.

### Added

- **Exclusive store lock** — persistent pools acquire a file lock (`store.lock`) preventing concurrent access from multiple processes; throws `StoreInUseException` with owner PID if store is already in use; OS releases lock automatically on crash
- **`mercury_version` MCP tool** — exposes server version at runtime via assembly `InformationalVersion`

### Fixed

- **Multi-process store corruption** — two `mercury-mcp` or `mercury` processes opening the same store would corrupt data; now the second process gets a clear error with actionable guidance

---

## [1.3.9] - 2026-03-17

QuadStorePool explicit store lifecycle — remove implicit creation side effects.

### Changed

- **`QuadStorePool` indexer (`pool["name"]`)** — now pure lookup; throws `KeyNotFoundException` if store doesn't exist (was: silently created store as side effect)
- **`Clear(name)` and `Switch(a, b)`** — now throw if stores don't exist (no implicit creation)
- **`PruneEngine`** — uses explicit `GetOrCreate("secondary")` for prune target

### Added

- **`QuadStorePool.EnsureActive(name)`** — creates store if needed, sets it as active; the proper API for initialization
- **`QuadStorePool.GetOrCreate(name)`** — creates store if needed, returns it; explicit about creation intent

### Fixed

- **Mercury MCP server fresh install** — `mercury-mcp` now calls `EnsureActive("primary")` on startup, fixing "No active store is set" error when `~/Library/SkyOmega/stores/mcp/` has no existing `pool.json`

---

## [1.3.8] - 2026-03-10

QuadIndex generic key fields and time-leading sort order (ADR-022).

### Changed

#### QuadIndex Generic Keys (ADR-022 Phase 1)
- **TemporalKey fields renamed** — `SubjectAtom`/`PredicateAtom`/`ObjectAtom` → `Primary`/`Secondary`/`Tertiary`; `GraphAtom` → `Graph`
- **QuadIndex method parameters** — `subject`/`predicate`/`obj` → `primary`/`secondary`/`tertiary`
- **QuadStore public API** — `obj` → `@object` (idiomatic C# keyword escape)
- **TemporalIndexType enum** — `SPOT`/`POST`/`OSPT`/`TSPO` → `GSPO`/`GPOS`/`GOSP`/`TGSP`

### Fixed

#### TGSP Index (ADR-022 Phases 2–3)
- **TGSP was a byte-for-byte duplicate of GSPO** — introduced `KeySortOrder` enum and `KeyComparer` delegate so TGSP uses `TimeFirst` sort order (ValidFrom leads), while GSPO/GPOS/GOSP use `EntityFirst`
- **Temporal range queries O(N) → O(log N + k)** — `CreateSearchKey` now produces time-leading bounds for `TimeFirst` indexes, enabling B+Tree seek instead of full scan

### Added

- **Page access instrumentation** (`#if DEBUG`) — `PageAccessCount`/`ResetPageAccessCount()` on `QuadIndex` for verifying index efficiency in tests
- **3 verification tests** — sort order correctness (TimeFirst, EntityFirst) and page access efficiency comparison

### Documentation

- **ADR-022** completed — all 4 phases implemented
- **Initial ADRs** for Lucy, James, Sky, and Mira cognitive components (Sky Omega 2.0)

---

## [1.3.7] - 2026-03-07

### Fixed

- **CLI argument validation** — prevent accidental store creation from unrecognized arguments

---

## [1.3.6] - 2026-03-05

CLI and MCP connectivity improvements.

### Added

- **`:attach` / `:a` REPL command** — attach to running MCP (or other Mercury instance) from within the CLI REPL, not just from the command line
- **`mercury_store` MCP tool** — exposes store path via MCP for Claude Code
- **`StorePathHolder`** — DI-injectable store path for MCP tools

### Fixed

- **Pipe prompt sync** — `ReadUntilPromptAsync` no longer false-matches `<...> ` in help text as a prompt, fixing delayed/out-of-sync responses in attached mode
- **`:detach` cleanup** — no more spurious "Cannot access a closed pipe" errors after detaching; graceful pipe disposal on all code paths
- **macOS store paths** — `MercuryPaths.Store()` now resolves to `~/Library/SkyOmega/stores/` on macOS instead of the non-standard `~/.local/share/`

### Changed

- **CLI prompt renamed** — `mercury>` → `cli>` for visual balance with `mcp>` and consistency with store names
- **Goodbye message** — now ends with double linefeed for cleaner terminal output

### Documentation

- All tutorials updated for `cli>` prompt
- ADR-006 updated for `cli>` prompt

---

## [1.3.0] - 2026-02-18

Breaking API surface changes: public facade layer and type internalization.

### Added

#### Public Facades (ADR-003)
- **`SparqlEngine`** — static facade for SPARQL query/update with `QueryResult`/`UpdateResult` DTOs, `Explain()`, `GetNamedGraphs()`, `GetStatistics()`
- **`RdfEngine`** — static facade for RDF parsing, writing, loading, and content negotiation across all six formats
- **`PruneEngine`** — static facade for dual-instance pruning with `PruneOptions`/`PruneResult` DTOs
- **`RdfTripleHandler`/`RdfQuadHandler`** — public delegates for zero-GC callback parsing

#### Public DTOs
- **`QueryResult`** — Success, Kind, Variables, Rows, AskResult, Triples, ErrorMessage, ParseTime, ExecutionTime
- **`UpdateResult`** — Success, AffectedCount, ErrorMessage, ParseTime, ExecutionTime
- **`StoreStatistics`** — QuadCount, AtomCount, TotalBytes, WalTxId, WalCheckpoint, WalSize
- **`PruneResult`** — Success, ErrorMessage, QuadsScanned, QuadsWritten, BytesSaved, Duration, DryRun
- **`PruneOptions`** — DryRun, HistoryMode, ExcludeGraphs, ExcludePredicates
- **`ExecutionResultKind`** enum — Empty, Select, Ask, Construct, Describe, Update, Error, ...

### Changed

#### Breaking: ~140 Types Internalized (ADR-003 Phases 3-4)
- All RDF parsers now internal: `TurtleStreamParser`, `NTriplesStreamParser`, `NQuadsStreamParser`, `TriGStreamParser`, `JsonLdStreamParser`, `RdfXmlStreamParser` — use `RdfEngine` instead
- All RDF writers now internal: `TurtleStreamWriter`, `NTriplesStreamWriter`, `NQuadsStreamWriter`, `TriGStreamWriter`, `RdfXmlStreamWriter`, `JsonLdStreamWriter` — use `RdfEngine` instead
- SPARQL internals now internal: `SparqlParser`, `QueryExecutor`, `UpdateExecutor`, `SparqlExplainer`, `FilterEvaluator`, `QueryPlanner`, `QueryPlanCache`, `LoadExecutor` — use `SparqlEngine` instead
- Content negotiation now internal: `RdfFormatNegotiator`, `SparqlResultFormatNegotiator` — use `RdfEngine.DetermineFormat()`/`NegotiateFromAccept()` instead
- Result writers/parsers now internal: `SparqlJsonResultWriter`, `SparqlXmlResultWriter`, `SparqlCsvResultWriter` and corresponding parsers
- OWL/RDFS reasoning now internal: `OwlReasoner`, `InferenceRules`
- **Mercury public surface reduced to 21 types** (3 facades, 2 protocol, 11 storage, 3 diagnostics, 2 delegates)

### Documentation

- **`docs/api/api-usage.md`** restructured around public facades (1,529 → 900 lines); all internal type examples removed
- **`docs/tutorials/embedding-mercury.md`** updated to use `SparqlEngine`, `RdfEngine` facades
- **CLAUDE.md** updated with Mercury public type count (21 types)
- **ADR-003** completed — Buffer Pattern for Stack Safety, extended to cover facade design and type internalization

---

## [1.2.2] - 2026-02-15

Complete tutorial suite and infrastructure fixes.

### Added

#### ADR-002 Tutorial Suite (Phases 1-5)
- **Phase 1 — The Front Door:** `getting-started.md` (clone to first query in 30 minutes), `mercury-cli.md`, `mercury-mcp.md`, examples README, CLAUDE.md and MERCURY.md bootstrap improvements
- **Phase 2 — Tool Mastery:** `mercury-sparql-cli.md`, `mercury-turtle-cli.md`, `your-first-knowledge-graph.md` (RDF onboarding), `installation-and-tools.md`
- **Phase 3 — Depth and Patterns:** `temporal-rdf.md`, `semantic-braid.md`, `pruning-and-maintenance.md`, `federation-and-service.md`
- **Phase 4 — Developer Integration:** `embedding-mercury.md`, `running-benchmarks.md`, knowledge directory seeding (`core-predicates.ttl`, `convergence.ttl`, `curiosity-driven-exploration.ttl`, `adr-summary.ttl`)
- **Phase 5 — Future:** `solid-protocol.md` (server setup, resource CRUD, containers, N3 Patch, WAC/ACP access control), `eee-for-teams.md` (team-scale EEE methodology with honest boundaries); Minerva tutorial deferred

### Fixed

#### AtomStore Safety (ADR-020)
- **Publication order fix** — store atom bytes before publishing pointer, preventing readers from seeing uninitialized memory
- **CAS removal** — removed unnecessary compare-and-swap on append-only offset
- **Growth ordering** — correct file growth sequencing

#### ResourceHandler Read Lock
- **Missing read lock** in `ResourceHandler` — added `AcquireReadLock`/`ReleaseReadLock` around query enumeration (ADR-021)

#### LOAD File Support
- **`LOAD <file://...>` wired into all update paths** — CLI, MCP tools, MCP pipe sessions, HTTP server
- **Thread affinity fix** — `LoadFromFileAsync` runs on dedicated thread via `Task.Run` to maintain `ReaderWriterLockSlim` thread affinity across `BeginBatch`/`CommitBatch`
- **CLI pool.Active initialization** — eagerly creates primary store to prevent `InvalidOperationException` on first access

### Documentation

- **ADR-002** status updated to "Phase 5 Partially Accepted"
- **STATISTICS.md** documentation lines updated to 26,292 (grand total 165,677)

---

## [1.2.1] - 2026-02-09

Pruning support in Mercury CLI and MCP, with QuadStorePool migration.

### Added

#### Pruning in Mercury CLI
- **`:prune` REPL command** with options: `--dry-run`, `--history preserve|all`, `--exclude-graph <iri>`, `--exclude-predicate <iri>`
- **QuadStorePool migration** — CLI now uses `QuadStorePool` instead of raw `QuadStore`, enabling dual-instance pruning via copy-and-switch
- **Flat-store auto-migration** — existing CLI stores at `~/Library/SkyOmega/stores/cli/` are transparently restructured into pool format on first run

#### Pruning in Mercury MCP
- **`mercury_prune` MCP tool** with parameters: `dryRun`, `historyMode`, `excludeGraphs`, `excludePredicates`
- **QuadStorePool migration** — MCP server now uses `QuadStorePool`, pruning switches stores seamlessly without restart

#### Infrastructure
- **`PruneResult`** class in Mercury.Abstractions for standardized pruning results
- **`Func<QuadStore>` factory constructor** for `SparqlHttpServer` — each request resolves store via factory, enabling seamless store switching after prune without HTTP server restart
- **Flat-store auto-migration** in `QuadStorePool` constructor — detects `gspo.tdb` in base path and restructures into `stores/{guid}/` + `pool.json`

### Changed

- **Mercury.Cli** — migrated from `QuadStore` to `QuadStorePool` (in-memory mode uses `QuadStorePool.CreateTemp`)
- **Mercury.Mcp** — migrated from `QuadStore` to `QuadStorePool` (`MercuryTools`, `HttpServerHostedService`, `PipeServerHostedService`)
- **SparqlHttpServer** — field changed from `QuadStore` to `Func<QuadStore>` factory; existing constructor preserved for backward compatibility

### Tests

- **17 new tests** (3,913 total): `ReplPruneTests` (7), `QuadStorePoolPruneTests` (6), `QuadStorePoolMigrationTests` (4)

---

## [1.2.0] - 2026-02-09

Namespace restructuring for improved code navigation and IDE experience.

### Changed

#### SPARQL Types Namespace (`SkyOmega.Mercury.Sparql.Types`)
- **Split `SparqlTypes.cs`** (2,572 lines, 37 types) into individual files under `Sparql/Types/`
- **New namespace** `SkyOmega.Mercury.Sparql.Types` — one file per type (Query, GraphPattern, SubSelect, etc.)
- Follows folder-correlates-to-namespace convention for better code navigation

#### Operator Namespace (`SkyOmega.Mercury.Sparql.Execution.Operators`)
- **Moved 14 operator files** from `Execution/` to `Execution/Operators/`
- **New namespace** `SkyOmega.Mercury.Sparql.Execution.Operators` — scan operators, IScan interface, ScanType enum
- Files: TriplePatternScan, MultiPatternScan, DefaultGraphUnionScan, CrossGraphMultiPatternScan, VariableGraphScan, SubQueryScan, SubQueryJoinScan, SubQueryGroupedRow, BoxedSubQueryExecutor, QueryCancellation, SyntheticTermHelper, SlotBasedOperators, IScan, ScanType

### Documentation

- **CLAUDE.md** updated with Operators/ and Types/ folder structure
- **STATISTICS.md** line counts updated

---

## [1.1.1] - 2026-02-07

Version consolidation and CLI improvements.

### Added

- **`-v`/`--version` flag** for all CLI tools (`mercury`, `mercury-mcp`, `mercury-sparql`, `mercury-turtle`)

### Changed

- **Centralized versioning** - `Directory.Build.props` is now the single source of truth for all project versions
- **Mercury.Mcp reset** from `2.0.0-preview.1` to `1.1.1` to align with unified versioning

---

## [1.1.0] - 2026-02-07

Global tool packaging, persistent stores, and Microsoft MCP SDK integration.

### Added

#### Global Tool Packaging (ADR-019)
- **`mercury`** - SPARQL CLI installable as .NET global tool
- **`mercury-mcp`** - MCP server installable as .NET global tool
- **`mercury-sparql`** - SPARQL query engine demo as global tool
- **`mercury-turtle`** - Turtle parser demo as global tool
- **Install scripts** - `tools/install-tools.sh` (bash) and `tools/install-tools.ps1` (PowerShell)

#### Persistent Store Defaults
- **`MercuryPaths`** - Well-known persistent store paths per platform
  - macOS: `~/Library/SkyOmega/stores/{name}/`
  - Linux/WSL: `~/.local/share/SkyOmega/stores/{name}/`
  - Windows: `%LOCALAPPDATA%\SkyOmega\stores\{name}\`
- **`mercury`** defaults to persistent store at `MercuryPaths.Store("cli")`
- **`mercury-mcp`** defaults to persistent store at `MercuryPaths.Store("mcp")`

#### Claude Code Integration
- **`.mcp.json`** - Dev-time MCP config for Claude Code at repo root
- **User-scope install** - `claude mcp add --scope user mercury -- mercury-mcp`

### Changed

#### Microsoft MCP SDK Migration
- **Replaced hand-rolled `McpProtocol.cs`** (~494 lines) with official `ModelContextProtocol` NuGet package (0.8.0-preview.1)
- **`[McpServerToolType]`** attribute-based tool registration via `MercuryTools.cs`
- **Hosted service model** - PipeServer and SparqlHttpServer as `IHostedService` implementations
- **`Microsoft.Extensions.Hosting`** - Proper application lifecycle management

#### CLI Library Extraction (ADR-018)
- Extracted CLI logic into testable libraries (`Mercury.Sparql.Tool`, `Mercury.Turtle.Tool`)

### Documentation

- **ADR-019** - Global Tool Packaging and Persistent Stores
- **ADR-018** - CLI Library Extraction
- **Mercury ADR index** updated with all 20 ADRs and correct statuses

---

## [1.0.0] - 2026-01-31

Mercury reaches production-ready status with complete W3C SPARQL 1.1 conformance.

### Added

#### SPARQL Update Sequences
- **Semicolon-separated operations** - Multiple updates in single request (W3C spec [29])
- **`ParseUpdateSequence()`** - Returns `UpdateOperation[]` for batched execution
- **`UpdateExecutor.ExecuteSequence()`** - Static method for atomic sequence execution
- **Prologue inheritance** - PREFIX declarations carry across sequence operations

#### W3C Update Test Graph State Validation
- **Expected graph comparison** - Tests now validate resulting store state, not just execution success
- **Named graph support** - `ut:data` and `ut:graphData` parsing from manifests
- **`ExtractGraphFromStore()`** - Enumerate store contents for comparison
- **Blank node isomorphism** - Correct matching via `SparqlResultComparer.CompareGraphs()`

#### Service Description Enrichment
- **`sd:feature` declarations** - PropertyPaths, SubQueries, Aggregates, Negation
- **`sd:extensionFunction`** - text:match full-text search
- **RDF output formats** - Turtle, N-Triples, RDF/XML for CONSTRUCT/DESCRIBE

### Changed

#### W3C Conformance (100% Core Coverage)
- **SPARQL 1.1 Query**: 421/421 passing (100%)
- **SPARQL 1.1 Update**: 94/94 passing (100%)
- **All tests** now validate actual graph contents, not just success status

### Fixed

#### SPARQL 1.1 CONSTRUCT/Aggregate Gaps (3 tests)
- **`constructlist`** - RDF collection `(...)` syntax in CONSTRUCT templates now generates proper `rdf:first/rdf:rest` chains
- **`agg-empty-group-count-graph`** - COUNT without GROUP BY inside GRAPH ?g now correctly returns count per graph (including 0 for empty graphs)
- **`bindings/manifest#graph`** - VALUES inside GRAPH binding same variable as graph name now correctly filters/expands based on UNDEF vs specific values

#### SPARQL 1.1 Update Edge Cases (10 tests)
- **USING clause dataset restriction** (4 tests) - USING without USING NAMED now correctly restricts named graph access
- **Blank node identity** (4 tests) - Same bnode label across statements now creates unique nodes per W3C scoping rules
- **DELETE/INSERT with mixed UNION branches** (2 tests) - UNION containing both GRAPH and default patterns now executes correctly via `_graphPatternFlags` tracking

### Documentation

- **ADR-002** status changed to "Accepted" - 1.0.0 operational scope achieved
- Release checklist complete per ADR-002 success criteria

---

## [0.6.2] - 2026-01-27

Critical stack overflow fix for parallel test execution.

### Fixed

#### Stack Overflow Resolution (ADR-011)
- **QueryResults reduced from 90KB to 6KB** (93% reduction)
  - Changed `TemporalResultEnumerator` from `ref struct` to `struct`
  - Pooled enumerator arrays in `MultiPatternScan` and `CrossGraphMultiPatternScan`
  - Boxed `GraphPattern` (~4KB) to move from stack to heap
- **All scan types dramatically reduced**:
  - `MultiPatternScan`: 18,080 → 384 bytes (98% reduction)
  - `DefaultGraphUnionScan`: 33,456 → 1,040 bytes (97% reduction)
  - `CrossGraphMultiPatternScan`: 15,800 → 96 bytes (99% reduction)
- **Parallel test execution restored** - Previously limited to single thread as workaround

### Changed

- Re-enabled parallel test execution in xunit.runner.json
- All 3,824 tests pass with parallel execution

### Documentation

- **ADR-011** completed - QueryResults Stack Reduction via Pooled Enumerators
- **StackSizeTests** added - Enforces size constraints to prevent regression

---

## [0.6.1] - 2026-01-26

Full W3C SPARQL 1.1 Query conformance achieved.

### Fixed

#### CONSTRUCT Query Fixes (5 tests now passing)
- **sq12** - Subquery computed expressions (CONCAT, STR) now propagate to CONSTRUCT output
  - Added `HasRealAggregates` to distinguish aggregates from computed expressions
  - Implemented per-row expression evaluation in subquery execution
- **sq14** - `a` shorthand (rdf:type) now correctly expanded in CONSTRUCT templates
- **constructwhere02** - Duplicate triple deduplication in CONSTRUCT WHERE
- **constructwhere03** - Blank node shorthand handling in CONSTRUCT WHERE
- **constructwhere04** - FROM clause graph context in CONSTRUCT WHERE

### Changed

#### W3C Conformance (100% core coverage)
- **SPARQL 1.1 Query**: 418/418 passing (previously 410/418)
- **SPARQL 1.1 Update**: 94/94 passing (unchanged)
- **Total W3C tests**: 1,872 passing

### Remaining Known Limitations
- `constructlist` - RDF collection syntax in CONSTRUCT templates (high complexity)
- `agg-empty-group-count-graph` - COUNT without GROUP BY inside GRAPH (high complexity)
- `bindings/manifest#graph` - VALUES binding GRAPH variable (high complexity)

---

## [0.6.0-beta.1] - 2026-01-26

Major W3C conformance milestone and CONSTRUCT/DESCRIBE content negotiation.

### Added

#### Content Negotiation for CONSTRUCT/DESCRIBE
- **RDF format negotiation** - Accept header parsing with quality values
- **Turtle output** (default) - Human-readable with prefix support
- **N-Triples output** - Canonical format for interoperability
- **RDF/XML output** - XML-based serialization

#### W3C Test Infrastructure
- **Graph isomorphism** - Backtracking search for blank node mapping
- **RDF result parsing** - Support for .ttl, .nt, .rdf expected results
- **CONSTRUCT test validation** - Previously skipped tests now enabled

### Changed

#### W3C Conformance (99% coverage)
- **Total tests**: 1,872 → 3,464 (W3C + internal)
- **SPARQL 1.1 Query**: 96% (215/224) - 9 skipped for SERVICE/entailment
- **SPARQL 1.1 Update**: 100% (94/94)
- **All RDF formats**: 100% conformance maintained

### Fixed

#### SPARQL Conformance Fixes
- **Unicode handling** - Supplementary characters (non-BMP) via System.Text.Rune
- **Aggregate expressions** - COUNT, AVG error propagation, HAVING multiple conditions
- **BIND scoping** - Correct variable visibility in nested groups
- **EXISTS/NOT EXISTS** - Evaluation in ExecuteToMaterialized path
- **CONCAT/STRBEFORE/STRAFTER** - Language tag and datatype handling
- **GRAPH parsing** - Nested group pattern handling
- **IN/NOT IN** - Empty patterns and expressions
- **GROUP BY** - Expression type inference

#### Parser Fixes
- **Turtle Unicode escapes** - \U escape sequences beyond BMP
- **Named blank node matching** - Consistent across parsers
- **Empty string literals** - Correct handling in result comparison

### Documentation

- **ADR-002** - Sky Omega 1.0.0 Operational Scope defined
- **ADR-010** - W3C conformance status updated
- **ADR-012** - Conformance fixes documented

---

## [0.5.0-beta.1] - 2026-01-01

First versioned release of Sky Omega Mercury - a semantic-aware storage and query engine with zero-GC performance design.

### Added

#### Storage Layer
- **QuadStore** - Multi-index quad store with GSPO ordering and named graph support
- **B+Tree indexes** - Page-cached indexes with LRU eviction (clock algorithm)
- **Write-Ahead Logging (WAL)** - Crash-safe durability with hybrid checkpoint triggering
- **AtomStore** - String interning with memory-mapped storage
- **Batch write API** - High-throughput bulk loading (~100,000 triples/sec)
- **Bitemporal support** - ValidFrom/ValidTo/TransactionTime on all quads
- **Disk space enforcement** - Configurable minimum free disk space checks

#### RDF Parsers (6 formats)
- **Turtle** - RDF 1.2 with RDF-star support, zero-GC handler API
- **N-Triples** - Zero-GC handler API + async enumerable
- **N-Quads** - Zero-GC handler API + async enumerable
- **TriG** - Full named graph support
- **RDF/XML** - Streaming parser
- **JSON-LD** - Near zero-GC with context handling

#### RDF Writers (6 formats)
- **Turtle** - With prefix support and subject grouping
- **N-Triples** - Streaming output
- **N-Quads** - Named graph serialization
- **TriG** - Named graph serialization with prefixes
- **RDF/XML** - Full namespace support
- **JSON-LD** - Compact output with context

#### SPARQL Engine
- **Query types** - SELECT, ASK, CONSTRUCT, DESCRIBE
- **Graph patterns** - Basic, OPTIONAL, UNION, MINUS, GRAPH (IRI and variable)
- **Subqueries** - Single and multiple nested SELECT
- **Federated queries** - SERVICE clause with ISparqlServiceExecutor
- **Property paths** - `^iri`, `iri*`, `iri+`, `iri?`, `path/path`, `path|path`
- **Filtering** - FILTER, VALUES, EXISTS, NOT EXISTS, IN, NOT IN
- **40+ built-in functions**:
  - String: STR, STRLEN, SUBSTR, CONTAINS, STRSTARTS, STRENDS, CONCAT, UCASE, LCASE, etc.
  - Numeric: ABS, ROUND, CEIL, FLOOR
  - DateTime: NOW, YEAR, MONTH, DAY, HOURS, MINUTES, SECONDS, TZ, TIMEZONE
  - Hash: MD5, SHA1, SHA256, SHA384, SHA512
  - UUID: UUID, STRUUID (time-ordered UUID v7)
  - Type checking: isIRI, isBlank, isLiteral, isNumeric, BOUND
  - RDF terms: LANG, DATATYPE, LANGMATCHES, IRI, STRDT, STRLANG, BNODE
- **Aggregation** - GROUP BY, HAVING, COUNT, SUM, AVG, MIN, MAX, GROUP_CONCAT, SAMPLE
- **Modifiers** - DISTINCT, REDUCED, ORDER BY (ASC/DESC), LIMIT, OFFSET
- **Dataset clauses** - FROM, FROM NAMED with cross-graph join support
- **SPARQL-star** - Quoted triples with automatic reification expansion
- **SPARQL EXPLAIN** - Query execution plan analysis

#### SPARQL Update
- INSERT DATA, DELETE DATA
- DELETE WHERE, DELETE/INSERT WHERE (WITH clause)
- CLEAR, DROP, CREATE
- COPY, MOVE, ADD
- LOAD (with size and triple limits)

#### Temporal SPARQL Extensions
- **AS OF** - Point-in-time queries
- **DURING** - Range queries for overlapping data
- **ALL VERSIONS** - Complete history retrieval

#### Query Optimization
- **Statistics-based join reordering** - 10-100x improvement on multi-pattern queries
- **Predicate pushdown** - 5-50x improvement via FilterAnalyzer
- **Plan caching** - LRU cache with statistics-based invalidation
- **Cardinality estimation** - Per-predicate statistics collection

#### Full-Text Search
- **TrigramIndex** - UTF-8 trigram inverted index (opt-in)
- **text:match()** - SPARQL FILTER function
- **Unicode case-folding** - Supports Swedish å, ä, ö and other languages

#### OWL/RDFS Reasoning
- **Forward-chaining inference** - Materialization with fixed-point iteration
- **10 inference rules**:
  - RDFS: subClassOf, subPropertyOf, domain, range
  - OWL: TransitiveProperty, SymmetricProperty, inverseOf, sameAs, equivalentClass, equivalentProperty

#### SPARQL Protocol
- **HTTP Server** - W3C SPARQL 1.1 Protocol (BCL HttpListener)
- **Content negotiation** - JSON, XML, CSV, TSV result formats
- **Service description** - Turtle endpoint metadata

#### Pruning System
- **PruningTransfer** - Dual-instance copy-and-switch compaction
- **Filtering** - GraphFilter, PredicateFilter, CompositeFilter
- **History modes** - FlattenToCurrent, PreserveVersions, PreserveAll
- **Verification** - DryRun, checksums, audit logging

#### Infrastructure
- **ILogger abstraction** - Zero-allocation hot path, NullLogger for production
- **IBufferManager** - Unified buffer allocation with PooledBufferManager
- **Content negotiation** - RdfContentNegotiator for format detection

### Architecture

- **Zero external dependencies** - Core Mercury library uses BCL only
- **Zero-GC design** - ref struct parsers, ArrayPool buffers, streaming APIs
- **Thread-safe** - ReaderWriterLockSlim with documented locking patterns
- **.NET 10 / C# 14** - Modern language features and runtime

### Testing

- **1,785 passing tests** across 62 test files
- **Component coverage**: Storage, SPARQL, parsers, writers, temporal, reasoning, concurrency
- **Zero-GC compliance tests** - Allocation validation

### Benchmarks

- **8 benchmark classes** - BatchWrite, Query, SPARQL, Temporal, Parsers, Filters, Concurrent
- **Performance baselines established** - Documented in CLAUDE.md

### Known Limitations

- SERVICE clause does not yet support joining with local patterns
- Multiple SERVICE clauses in single query not yet supported
- TrigramIndex uses full rebuild on delete (lazy deletion not implemented)

[1.3.8]: https://github.com/bemafred/sky-omega/releases/tag/v1.3.8
[1.3.7]: https://github.com/bemafred/sky-omega/releases/tag/v1.3.7
[1.3.6]: https://github.com/bemafred/sky-omega/releases/tag/v1.3.6
[1.3.0]: https://github.com/bemafred/sky-omega/releases/tag/v1.3.0
[1.2.2]: https://github.com/bemafred/sky-omega/releases/tag/v1.2.2
[1.2.1]: https://github.com/bemafred/sky-omega/releases/tag/v1.2.1
[1.2.0]: https://github.com/bemafred/sky-omega/releases/tag/v1.2.0
[1.1.1]: https://github.com/bemafred/sky-omega/releases/tag/v1.1.1
[1.1.0]: https://github.com/bemafred/sky-omega/releases/tag/v1.1.0
[1.0.0]: https://github.com/bemafred/sky-omega/releases/tag/v1.0.0
[0.6.2]: https://github.com/bemafred/sky-omega/releases/tag/v0.6.2
[0.6.1]: https://github.com/bemafred/sky-omega/releases/tag/v0.6.1
[0.6.0-beta.1]: https://github.com/bemafred/sky-omega/releases/tag/v0.6.0-beta.1
[0.5.0-beta.1]: https://github.com/bemafred/sky-omega/releases/tag/v0.5.0-beta.1
