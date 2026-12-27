# Roadmap

*Revised 2026-12-27. This is the plan as we see it now, and it changes as we learn. It gives no dates.*

Sky Omega is meant to become an assistant of its own: one that remembers, reasons with care, can use any language model,
and meets you where you work. This page says how far that has come and what we do next.

## Where we are

| Part | What it is | State |
|---|---|---|
| **Mercury** | The memory's storage: facts, how they connect, and when each was remembered and forgotten | In daily use |
| **DrHook** | A .NET debugger that an AI can drive | In use, and being hardened |
| **Lucy** | Memory in terms of remembering and recalling, on top of Mercury | A first form: a skill and two hooks for Claude Code in this repository. No library yet |
| **Mira** | What you see and use | Mercury's and DrHook's command-line tools. Omega, a terminal application, has a working trial |
| **Sky** | Language: one way to reach many language models, in the cloud and on your own computer | Designed, not built |
| **James** | Guidance: what to ask, when, and whether a conclusion has earned its place | Designed, not built |
| **Minerva** | Running language models ourselves, with nothing but .NET and the computer's own hardware | Designed; the code is only a beginning |

Until Sky and James exist, Claude Code and Codex do their work, with Mercury as the memory.

## What comes next

In this order. DrHook and Mercury keep getting better alongside.

1. **Release 1.13.0**, the first full release published on GitHub
   ([ADR-012](../adrs/ADR-012-releases-on-github.md)).
2. **Finish hardening DrHook**, so that it stays dependable when the program it debugs is not
   ([ADR-016](../adrs/drhook/ADR-016-debugger-resilience-and-recovery.md)).
3. **Omega on the desktop**: a terminal for macOS, Linux and Windows. It grows only where real work shows a need
   ([Mira ADR-004](../adrs/Mira/ADR-004-omega-terminal-first.md)).
4. **Omega on iPhone and iPad**: an application of its own that shares Omega's terminal core, and starts as a trial.
   Android may follow.
5. **Lucy** as a library: remember, recall and consolidate, without writing SPARQL
   ([Lucy ADR-001](../adrs/Lucy/ADR-001-semantic-memory-architecture.md)).
6. **Sky's pool of language models**: cloud services and models on your own computer behind one interface. One model
   can be replaced by another, and sensitive content can be kept on your own computer
   ([Sky ADR-001](../adrs/Sky/ADR-001-llm-pool-architecture.md)).
7. **James**, who decides what Sky is asked and uses what Lucy remembers
   ([James ADR-001](../adrs/James/ADR-001-epistemic-state-machine.md)).
8. **Minerva**, the sovereign core: language models run by our own code, on your own computer. She joins Sky's pool, and
   Sky Omega can then think without anyone else's service or program
   ([Minerva's decision records](../adrs/minerva/README.md)).

Sky's pool comes before James because James needs a model to direct. It does not wait for Minerva: local models can run
in existing programs such as Ollama until then.

Minerva comes last on purpose. She will run open source models, and those are developing fast: the longer she waits, the
better the models she starts with.

The decision records for steps 3 to 8 are proposals. Each is tried out and accepted before it is built.

## What 2.0 means

Sky Omega 2.0 is reached when Lucy, James, Sky, Mira and Minerva work together as one assistant, which keeps its memory
and its character from one conversation to the next. With Minerva it can do so entirely on your own computer. Cloud
models remain a choice, never a condition.

It is a degree of maturity, not a date. Until then the versions are 1.13, 1.14 and so on: the middle number goes up when
something is added, the last when something is only corrected. That is why this page ties no step but the first to a
version.

## Earlier plans

These are kept as history:

- [Cognitive layers](cognitive-layers.md), May 2026: the plan this page replaces
- [Production hardening](production-hardening-1.8.md), April and May 2026: the way to 1.8.0
- [Cycle 10](cycle-10-multi-fix-plan.md) and [Phase 7c, round 1](phase-7c-round-1.md): two rounds of making Mercury load
  faster

What each version brought is in the [changelog](../../CHANGELOG.md).
