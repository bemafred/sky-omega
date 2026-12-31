# Limit: The statistics walk the store's first index

**Status:**        Latent
**Surfaced:**      2026-12-31, by [ADR-072](../adrs/mercury/ADR-072-what-the-statistics-count.md) Q1, a limit of its D3,
                   accepted by Martin the same day.
**Last reviewed:** 2026-12-31
**Promotes to:**   an ADR when the walk is measured at more than a second on a store that takes writes.

## Description

The quads a store asserts now are counted by one walk of its GSPO index, with the rule every read uses, and the same
walk lists the named graphs (ADR-072 D3). Nothing is kept between calls, so the count cannot differ from what a query
returns, and it takes time in proportion to the entries the store holds. `:stats`, `mercury_stats`, each `/status`
request and each load of Mercury's page make the walk; `:graphs` and `mercury_graphs` make one of their own.

The walk is made under the store's read lock, so a write waits for it
([ADR-066](../adrs/mercury/ADR-066-a-write-waits-for-the-reads-in-progress.md)).

A Reference store makes no walk (ADR-072 D4): its count is its entry count, and its graphs are found by a seek for
each.

## Trigger condition

- A Cognitive, Graph or Minimal store large enough that the walk takes more than a second. At the measured rate that
  is some tens of millions of entries with the index's pages in memory, and fewer when they are read from disk.
- A page or a monitor that asks `/status` often on such a store: every request is a walk, and anyone who reaches the
  endpoint can ask.

## Current state

- Measured on zbook, 2026-12-31, with
  [tools/probes/what-the-statistics-count](../../tools/probes/what-the-statistics-count/), Release, 2,000,000 quads in
  200 named graphs: the statistics take 14 to 23 ms on a Graph store and 29 to 91 ms on a Cognitive store, the first
  call the slowest. `SELECT (COUNT(*) …)` over the same takes 2.2 to 4.9 s.
- Not measured: a store larger than that, or one whose pages are not in memory.
- No store of ours that takes writes is near the trigger: an individual's memory holds a few thousand entries. The
  Wikidata store, 21.3 billion quads, is a Reference store.

## Candidate mitigations

- **The walk's result remembered until the store's next write.** It helps a store that is read much and written
  seldom, and nothing else changes.
- **A count kept in the index file's header**, raised and lowered at each write, as the entry count is. It answers in
  constant time. It changes every store's files, has to stay exact through a crash and a recovery as ADR-058 made
  the entry count, and is out of date after an older version of Mercury has written to the store.
- Either leaves what the two numbers mean as ADR-072 decided it.
