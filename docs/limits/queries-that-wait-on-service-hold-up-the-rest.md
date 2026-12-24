# Limit: Queries that wait on SERVICE hold up every other request

**Status:**        Latent
**Surfaced:**      2026-12-24, by a test that failed in CI on macOS x64 (run 51494786721), whose query could not connect
                   to an endpoint that was listening.
**Last reviewed:** 2026-12-24
**Promotes to:**   an ADR when a server of ours answers late, or says that a listening endpoint could not be connected
                   to, while its queries wait on SERVICE.

## Description

A query runs on one thread from its start to its last row, and holds it while its SERVICE call waits for the endpoint
(`TreeJoinExecutor`, `ExecuteSelectAsync(...).GetAwaiter().GetResult()`). In a server that is a thread of .NET's pool.
The pool starts with as many as there are processors, and adds more only slowly when all are held. Until then every
other request waits for a thread, also one that needs no SERVICE.

The call itself needs threads of the same pool, to connect and to read the answer. Its 5 s to connect run while it waits
for them, so a call can say that a listening endpoint could not be connected to.

## Trigger condition

- Many more queries waiting on SERVICE at once than the machine has processors, in one process.
- Any other work that blocks the pool's threads in the same process, as Mercury.Tests' did.

## Current state

- `mercuryd` on zbook, 2026-12-24, at `fdd6ea27`, given four processors, with queries that wait on an endpoint that does
  not answer, all sent at once. No query failed, here or among those that waited:

  | Waiting on SERVICE | A query of the store took | A SERVICE call to a quick endpoint took |
  |---|---|---|
  | 8 | 0.0 s | 0.0 s |
  | 32 | 1.3 s | 1.5 s |
  | 64 | 8.8 s | 9.0 s |
  | 128 | 24.8 s | 25.0 s |

- In Mercury.Tests the false "could not be connected to" was reproduced: 4 of 12 runs with 100 or 150 blocking work
  items in the pool, and none of 12 when the pool starts with 100 threads. The project sets that since 2026-12-24.
- The servers' users today are a few sessions, whose queries rarely use SERVICE.

## Candidate mitigations

- **More threads from the start** in the servers (`ThreadPoolMinThreads`), as Mercury.Tests has: it moves the limit and
  does not remove it.
- **A thread of its own for each query**, so that a query that waits holds none of the pool's.
- **A bound on how many queries wait on SERVICE at once**, with an answer that says so.

## References

- [ADR-066](../adrs/mercury/ADR-066-a-write-waits-for-the-reads-in-progress.md) D5, the connect timeout.
- [A stop waits for a query's SERVICE calls](a-stop-waits-for-a-querys-service-calls.md).
