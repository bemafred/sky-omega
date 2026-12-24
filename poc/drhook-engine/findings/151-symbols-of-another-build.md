# Finding 151 — after an edit, `dotnet run x.cs` leaves the last build's .pdb beside the new program, and DrHook read it as the program's

**Status:** measured and mended 2026-12-24 on omega (macOS 27 arm64, SDK 11.0.101). Found by sky-zbook the same day on Linux x64.

## Why

After an edit of a file-based program, a launch with a source breakpoint ran past it, five times of five on zbook, and the
reply said nothing about symbols. DRHOOK.md knew the symptom since ADR-014 as a stale cache.

## What is on disk

One program, `x.cs`, run, edited, and run again with `dotnet run x.cs`. Each .pdb has an id, and the module names the id of
its own in its CodeView entry.

| File | First run | After the edit |
|---|---|---|
| `bin/debug/x.dll` names | `c3f4af4d…` | `0e91100b…`, new |
| `bin/debug/x.pdb` is | `c3f4af4d…` | `c3f4af4d…`, **the build before's** |
| `obj/debug/x.pdb` is | `c3f4af4d…` | `0e91100b…`, right |

The module also names a path, and it is the one in `obj/debug`: the right file is where the compiler wrote it. An explicit
`dotnet build x.cs` renews both.

`SymbolReader` opened the file beside the module and compared nothing. A breakpoint was then set where the line had been in
the build before, or refused.

## The change

- **A .pdb is taken only when its id is the one the module names:** the file beside the module first, then the one at the
  path the module names. A path on a network share is not asked for.
- **When the only one found is another build's, it is not used,** and the replies about a breakpoint that has not bound name
  the module and the file.
- **A single-file app's sidecar is held to the same rule,** with the module's image read from the target's memory.

## Checked

| Check | Result |
|---|---|
| drhook-mcp on an edited `x.cs`, line 7, before | "Could not set breakpoint at …x.cs:7" |
| the same, after | stops at `x.cs:7` |
| `SymbolReaderTests`, two new, and `SourceBreakpointBindingTest`, one new | pass; with the comparison taken out, all three fail |
| `single-file-smoke.cs`, `single-file-embedded-smoke.cs` | pass |

The embedded one failed after the portable one had run in the same folder, before the change too: the portable build in `obj`
was taken as up to date, and nothing was embedded. It starts from a clean `obj` now.

## Not covered

A source file edited after the build, with no new build, is another matter: module and .pdb belong together, and the file on
disk is newer than both. The .pdb carries a checksum of each source file that could tell it. DrHook does not compare it.
