# ADR-072: What the Statistics Count — the Quads a Query Returns, and What the Store Holds Beside Them

**Status:** Accepted — 2026-12-31

Drafted by zbook on 2026-12-31. Martin read Mercury's page for the `shared` store on elite that day: 2 quads, 6 atoms,
and a sample query that returned nothing. He asked for this proposal, and accepted it the same day ("ADR-072
accepted."). Where a question has a proposal, the proposal is what was accepted.

**Related:** [ADR-064](ADR-064-a-facts-states.md) (M2, which this changes), [ADR-061](ADR-061-a-facts-own-times.md), [ADR-058](ADR-058-wal-replay-restores-consistent-store.md), [ADR-069](ADR-069-mercurys-own-page-and-a-store-behind-a-web-server.md), [ADR-066](ADR-066-a-write-waits-for-the-reads-in-progress.md)

## Why

A reader takes "quads" to mean what a query would return. The number shown is something else: how many entries the
store's first index holds, and a deleted quad's entry stays there. A store in which everything was deleted says it
holds quads, and no query finds one.

The store on elite is right in what it holds. The word is wrong for the number, in four places: the REPL's `:stats`,
the MCP tool `mercury_stats`, the `/status` answer, and the page.

Two more faults stand beside it, found while looking, and they belong to the same question, what a store holds now:

- **A Reference store cannot list its graphs.** `/status` answers 500 there, so the page shows nothing, and `:graphs`
  ends `mercury` with an unhandled exception.
- **"Storage" is not the store's size.** It is the bytes of the atoms' text plus the log. The `shared` store says
  225 B. A scratch store of 2,000,000 quads took 1.2 GB on disk; what its statistics said of storage was not read.

## Today

- `QuadStore.GetStatistics` takes the count from the GSPO index, and every index class answers with the entry count
  of its file (`QuadCount => _file.EntryCount`). [ADR-058](ADR-058-wal-replay-restores-consistent-store.md) made that
  count exact for a named transaction, across a crash.
- An entry is, by profile:

  | Profile | An entry is | A delete |
  |---|---|---|
  | Cognitive | one period of a fact, from memorized to forgotten (ADR-061) | ends the period; the entry stays |
  | Graph, Minimal | one fact, with its latest version (ADR-064) | raises the version to an even one; the entry stays |
  | Reference | one quad of the load | there is none |

- ADR-064 says so as part of its model: "A client sees the facts whose latest version is odd. The quad count counts
  every fact the store holds" (M2). The count is as decided. What was not decided is that the four places show it
  under the word a reader takes for the other number.
- Listing the named graphs already walks GSPO from end to end, with the rule a read uses (what is remembered now, what
  is asserted now), and keeps each graph it passes. `/status` does that walk on every request, and so do `:graphs`
  and `mercury_graphs`.
- `GetNamedGraphs` has no branch for the Reference profile and throws.

## Decisions

### D1. "Quads" is what the store asserts now

The quad count is the number of quads a query for everything returns, in the default graph and the named graphs
together:

| Profile | Quads |
|---|---|
| Cognitive | the facts remembered now: the periods that are open |
| Graph, Minimal | the facts asserted now: those whose latest version is odd |
| Reference | every entry |

### D2. What the store holds beside them has a word of its own: "held"

The entry count stays, and stays exact as ADR-058 made it. It is shown as `held`, beside the quads, never in their
place:

| Profile | Held |
|---|---|
| Cognitive | every period, the forgotten ones too |
| Graph, Minimal | every fact the store holds, the retracted ones too |
| Reference | the same number as the quads |

ADR-064 M2's last sentence changes with this, and gets a dated note when this record is accepted: the held count
counts every fact the store holds; the quad count counts those asserted now.

### D3. The quads are counted by the walk that lists the graphs

One walk of GSPO, with the rule a read uses, gives both the quad count and the named graphs. Nothing new is stored.

- **It is right by construction.** The count is made by the read path, so it cannot disagree with what a query
  returns.
- **No file changes.** An existing store needs nothing done to it, an older version of Mercury reads the same files
  as before, and there is no second count to keep exact through a crash and a recovery.
- **The cost is one pass over the index**, and `/status` pays it already for the graph list. Measured on zbook, on
  scratch stores of 2,000,000 quads in 200 graphs, three runs each:

  | Profile | The walk | `SELECT (COUNT(*) …)` over the same |
  |---|---|---|
  | Graph | 19 to 21 ms | 4.7 to 4.8 s |
  | Cognitive | 37 to 94 ms | 4.5 to 4.6 s |

  `:stats` and `mercury_stats` make no walk today, and get this one.

### D4. A Reference store lists its graphs, and counts without a walk

- A Reference store deletes nothing (ADR-064 M1), so its quad count is its entry count, read from the file's header.
- Its graphs are found by seeking: GSPO is ordered by graph first, so from one graph's first entry the next graph is
  one seek away. A walk is not an option there: the Wikidata store holds 21.3 billion quads.
- With that, `/status`, the page, `:graphs` and `mercury_graphs` work on every profile.

### D5. The four places say the same two numbers

| Place | Shows |
|---|---|
| `:stats` | `Quads:` and, beneath it, `Held:` |
| `mercury_stats` | the same two lines |
| `/status` | `quads` and `held` |
| The page | the quads, as today; and when more is held, a line beneath it saying how many more |

The public type `StoreStatistics` keeps `QuadCount`, with D1's meaning, and gets `HeldCount`. The change of meaning is
named in the changelog: a program that read `QuadCount` as the entry count reads `HeldCount` from then on.

### D6. The bootstrap rule asks whether the store holds anything

`MERCURY.md` and `CLAUDE.md` say to load the bootstrap knowledge when `mercury_stats` shows zero quads. With D1 a
store in which everything is forgotten shows zero quads, and it is not a new store. The rule becomes: when it holds
nothing (`Held: 0`).

## Questions

### Q1. What a walk costs on a large store

The walk is linear in the entries, and it is made under the store's read lock, so a write waits for it
([ADR-066](ADR-066-a-write-waits-for-the-reads-in-progress.md)). At the measured rate a store of 100 million entries
would take one to two seconds with its pages in memory, and longer when they are read from disk. Neither is measured.

No store of ours that takes writes is near that size: this individual's memory holds 2,857 entries. The Wikidata
store is a Reference store and makes no walk (D4).

**Proposal:** nothing more now. The limit goes into the limits register (`docs/limits/`) with its trigger: a store
that takes writes on which the walk is measured at more than a second. What then is under [Not chosen](#not-chosen).

### Q2. What "storage" should say

Today it is the atoms' text plus the log. What a reader wants is how much the store takes. The files' lengths do not
say that: an index file is 1 GB long from its first byte, and mostly holes.

**Proposal:** a number the store can state without asking the operating system: the pages each index has in use, the
atoms' text and tables in use, the trigram index and the log. It needs a reading of each file's own header, and it is
not in this record's steps: it is a second change, decided when this one is done.

### Q3. The words on the page for a Cognitive store

"Held" is true of every profile and says little to a reader of a memory. A Cognitive store could say "remembered"
for the quads and "forgotten periods" for the rest; a Graph store "retracted".

**Proposal:** the page and the two text places use the profile's own words; `/status` and `StoreStatistics` keep the
two plain names, `quads` and `held`.

### Q4. This individual's store holds 155 entries that no read returns

Read on zbook's live store, 2026-12-31, on 1.14.0-preview.1:

| | Count |
|---|---|
| Entries in GSPO (`mercury_stats`) | 2,857 |
| Periods a read returns with `INCLUDING FORGOTTEN`, named graphs and default graph | 2,702 |
| Remembered now | 2,584 |

On a scratch Cognitive store written by the same version the first two are equal: 4 and 4, for three facts of which
one was memorized twice and one is still remembered. So the 155 come from this store's history under older versions.
They are not explained here. [ADR-061](ADR-061-a-facts-own-times.md) LQ5 lists such differences, counted on omega's
memory store, that wait for a rule; zbook's store has not been compared index by index. No repair runs on a live
store before the rule is decided.

**Proposal:** `held` shows the entry count as it is, 2,857, and this record changes nothing in the store. The 155 are
added to LQ5's list as a difference to explain.

## Not chosen

1. **A count kept in the index file's header**, raised and lowered at each write, as the entry count is.
   - It answers in constant time, and that is all it adds.
   - It changes every store's files, the live ones too, and the count of an existing store has to be made once by a
     walk in any case.
   - It has to stay exact through a crash and a recovery, which took ADR-058 a mechanism of its own for the entry
     count. A count that drifts is wrong without a sign, where a walk cannot be.
   - A store written by an older version after that has a count that is out of date.
   - It is the way to go when Q1's trigger is met, and it changes nothing in what the two numbers mean.
2. **Remembering the walk's result until the next write.** One more thing to keep right, for a cost nobody has met.
   It comes before 1 if the trigger is met by reads alone.
3. **Changing the word and keeping the number.** A page that says "entries: 2" for an empty store is true, and still
   does not answer what a reader asks: how much is in it.
4. **Counting with SPARQL.** The same answer, 50 to 240 times slower (D3's table).

## Steps

Each test states what it shows in plain words, and fails when the change it tests is undone.

1. **Tests first, on each profile that takes writes:** after asserts, retracts and asserts again, the quads equal
   what `SELECT` returns and the held count equals the entries; an emptied store says 0 quads and holds what it
   held. On Cognitive, a fact forgotten and memorized again is one quad and two periods.
2. **The Reference store:** tests that it lists its graphs, that `/status` answers and `:graphs` returns, and that no
   walk is made (the listing of a store with few graphs and many quads reads a bounded number of pages).
3. **The store:** one walk that gives the count and the graphs; the Reference branch by seeks.
4. **The four places** (D5), and the page's line.
5. **The words:** ADR-064's note (D2), `MERCURY.md` and `CLAUDE.md` (D6), the tutorials and `docs/api/api-usage.md`
   where they show `:stats` output, the changelog, the limits register (Q1).
6. **Before a release reaches a live store:** the run on copies, as for every release, with the two numbers of the
   old and the new version side by side.

### Built 2026-12-31, on zbook

Steps 1 to 5 are built, but for the changelog. Whether the record is Completed is Martin's review.

- **The store.** `QuadStore.CountCurrent` makes the walk and returns the count with the named graphs.
  `QuadStore.GetStatistics` reads no index and names its first number `HeldCount`. `GetNamedGraphs` lists a Reference
  store's graphs by `ReferenceQuadIndex.QueryFromGraph`, one seek for each.
- **The statistics.** `SparqlEngine.GetStatistics` takes the read lock for the walk. `StoreStatistics` has
  `QuadCount`, `HeldCount`, `NamedGraphs`, and the profile's words for the two counts (Q3): "remembered now" and
  "periods, the forgotten ones too"; "asserted now" and "facts, the retracted ones too".
- **The places.** `:stats` and `mercury_stats` print `Quads:` and `Held:` with those words; `/status` has `quads` and
  `held` and takes its graphs from the same walk; the page writes "N more periods held" or "N retracted" under the
  quads when more is held. On a Cognitive store the page says "periods held" and not "forgotten": Q4's entries are
  held and no read returns them as forgotten.
- **A fifth place, found while building:** mercury-sparql's `.count` said "Store contains N triples" from the entry
  count. It counts what a query returns now. The pruning's log line said "quads" of the source's entries and says
  "entries".
- **Tests.** `WhatTheStatisticsCountTests` (7) and, for the MCP tool, `StatsOutputTests` (1). Each of 17 mutations
  that undo one part of the change makes at least one of them fail: the quads taken from the held count; a walk
  without the read's rule, on each profile; a Reference listing by a walk (1,000 rows read where 3 are), refused as
  before, or started at the default graph; each place without its `Held` line or its word. Mercury.Tests: 7,117
  tests, 0 failed, 159 skipped; Mercury.Hosting.Tests 89, 0 failed; Mercury.Mcp.Tests 5, 0 failed.
- **Measured again on the built code**, with
  [`tools/probes/what-the-statistics-count`](../../../tools/probes/what-the-statistics-count/): 2,000,000 quads, the
  statistics in 14 to 23 ms on Graph and 29 to 91 ms on Cognitive; after every second quad is deleted they say
  1,000,000 quads and 2,000,000 held.
- **Tried with the built `mercury`:** a Graph store whose two quads were deleted says `Quads: 0 asserted now` and
  `Held: 2 facts, the retracted ones too`, and `/status` says `"quads":0,"held":2`; on a Reference store `:graphs`
  answers.
- **Not done:** the page's line was read, not run in a browser, and the page has no tests of its own yet. The
  changelog names the change of `QuadCount`'s meaning at the release, with the release's other entries. Step 6 comes
  with that release. Q2, what "storage" says, is not started.

## Evidence

**Tried, 2026-12-31:**

- **elite, `shared` (Graph), mercuryd 1.14.0-preview.1.** `/status`: 2 quads, 6 atoms, 225 bytes, log at transaction
  4, no graphs. `SELECT` over the default graph and over the named graphs: no rows. `INCLUDING FORGOTTEN` is refused
  on a Graph store, so the two entries cannot be shown.
- **zbook, a scratch Graph store, `mercury` 1.14.0-preview.1.** `INSERT DATA` of two triples: `:stats` says 2 quads.
  `DELETE DATA` of both: `:stats` says 2 quads, and both `SELECT`s return nothing.
- **zbook, scratch stores of 2,000,000 quads**, a probe on Mercury's public types, Release build at `9f0a0f04`. After
  the writes the statistics say 2,000,000 and so does `COUNT(*)`; after every second quad is deleted the statistics
  say 2,000,000 and `COUNT(*)` says 1,000,000, on Graph and on Cognitive. The walk's times are in D3; after the
  deletes it took 15 to 17 ms on Graph and 28 to 30 ms on Cognitive.
- **zbook, a scratch Reference store.** `:stats` answers. `:graphs` ends `mercury` with `ProfileCapabilityException`,
  unhandled. `/status` answers 500 with the same message; the page itself is served.
- **zbook's live store and a scratch Cognitive store:** Q4's numbers.

**Read, not tried:** the walk on a store larger than 2,000,000 quads, or with its pages not in memory; a seek from
graph to graph on a Reference index; what `TotalBytes` says on a Reference store.
