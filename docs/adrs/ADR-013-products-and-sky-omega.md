# ADR-013: Products, and What Is Built on Them — Mercury Is Not a Part of Sky Omega

**Status:** Accepted — 2027-01-01

**Related:** [ADR-003 — Mercury's public types](ADR-003-mercury-encapsulation-and-api-surface.md); [ADR-009 — Dependency policy](ADR-009-substrate-dependency-policy.md); [ADR-012 — Releases on GitHub](ADR-012-releases-on-github.md), whose amendment follows from this; [Mira ADR-005 — Dialog](Mira/ADR-005-messages-between-participants-kept-in-a-store.md)

Written by zbook from a discussion with Martin on 2027-01-01, and accepted by him the same day. sky-omega read it for
DrHook before that, and D1, D2, D4 and D6 say what it added. D8, the renaming in D6 and the answer to Q1 are built for
Mercury.

## Context

Everything here has one name in front: `SkyOmega.Mercury`, `SkyOmega.DrHook`, `SkyOmega.Minerva`. The name says that
Mercury is a part of Sky Omega. The code says otherwise. Mercury is an RDF store with SPARQL, and DrHook is a debugger
for .NET. Somebody can want either without having heard of Sky Omega, and no project of theirs refers to anything that
is Sky Omega's own.

Two things make the question one of today:

- **Mercury is to be had as a library,** for a program that embeds it (ADR-012's amendment). A package's name
  and its namespaces are in every user's code from the first version on, and a name once used at nuget.org stays used.
  Nothing of ours is there yet.
- **The repository belongs to the organization Canyala since 2027-01-01,** and so does our account at nuget.org. What
  Canyala makes can be more than Sky Omega.

Should Mercury then have two incarnations: one inside Sky Omega, and one outside it, for embedding?

## Decisions (proposed)

### D1. There are products, and there is Sky Omega, which is built on them

The test is one question: **is it of use to somebody who has never heard of Sky Omega?**

| | What it is | Name |
|---|---|---|
| Mercury | an RDF store with SPARQL | `Canyala.Mercury` |
| DrHook | a debugger and observer of running .NET programs, driven by an AI assistant, with views for the person beside it | `Canyala.DrHook` |
| Dialog | messages between participants, people and AI assistants alike, kept in a store | `Canyala.Dialog` |
| Minerva | inference with local models; its name when it has something to publish | `Canyala.Minerva` |
| Lucy, James, Sky, Mira | the parts of an individual, which have their meaning together | `Canyala.SkyOmega.*` |

Canyala is who makes them, as the first word of a .NET name usually says. A product's tools are the product's:
`mercury`, `mercuryd` and `mercury-mcp` are of use to anybody who has an RDF store.

To be a product is not to be a substrate. Mercury, DrHook and Minerva are substrates, and ADR-009 says what they may
depend on. Dialog is an application that embeds Mercury through its public types, and may take what ADR-009 allows a
host and a surface (Mira ADR-005, D8). Our Laboratory is its first user. What Dialog says of a participant or a message
has to hold for others' participants too.

### D2. Sky Omega may depend on a product, and a product never on Sky Omega

A product may depend on another product. No product refers to a project, a package or a namespace of `SkyOmega`. What
Sky Omega needs of a product is asked for as anybody else would ask, and is added when it makes sense for the product.

Dialog is built on Mercury and cannot do without it. DrHook can, and stays so: its debugger, its MCP server and its
views refer to nothing of Mercury's, and somebody who wants a debugger gets no store with it. Only `DrHook.Capture`,
which keeps debug sessions in a store, embeds Mercury. It uses Mercury's public types alone, and is not an installed
tool.

The references between our projects hold this already. One name does not, `SkyOmega.Bcl`, and it goes away (D8).

### D3. There is one Mercury

One body of code serves both the program that embeds it and Sky Omega. What differs between them has its place already:

- **What a store is for** is its profile, chosen when it is made: Cognitive keeps the times of memory, Graph and the
  others do not.
- **How fast it may change** is its version: a release for those who depend on it, a prerelease for us.
- **How it is presented** is the package's own readme and description.

A second body of code would have every correction of storage and recovery made and tested twice. And once the two
differed in what they write, a store made by one could be closed to the other.

*What would reopen this:* memory and embedding asking opposite things of the engine, which no profile can hold.

### D4. The library has a version series of its own, from 1.0.0

Its version is a promise about its public types (ADR-003). The tools' version says which release they came in. With one
number for both, a change in a tool would move the library's, and a break in the library would be hidden in a series
that moves for other reasons.

The first version is `1.0.0-preview.N`, and it promises nothing. `1.0.0` promises. This needs a change in the release
workflow, which today gives every project the tag's version: see ADR-012's amendment, A9.

DrHook has no such series, for no library of it is published or planned. What its users hold is its commands and its
MCP tools, and they have the release's version.

### D5. A product does not need a repository of its own

They stay in this one. It is how the work is done: between 2026-10-01 and 2027-01-01, 144 commits changed Mercury's
library (`Mercury`, `Mercury.Abstractions`, `Mercury.Runtime`), and 34 of them also changed a tool, another library on
Mercury, or DrHook. With a repository each, those would have been two commits with a package between them. Several
projects also see Mercury's internals: `Mercury.Solid`, `Mercury.Pruning`, the two tool libraries and `mercury-mcp`.

*What would reopen this:* those projects managing with the public types, and changes that cross the border becoming
rare. A product can then be taken out with its history, and its name does not change by it.

### D6. Each name is changed where it costs least

1. **The library's projects, before they are first published:** package, assembly and namespaces, with D8's move in the
   same step. Afterwards the change would break every user's code. 234 files declare the namespaces, and 657 name them.
2. **The installed tools' packages, Mercury's and DrHook's, at 2.0.** Two packages cannot both give the command
   `mercury`, so an installation must remove the old one first. That is for a major version, and the notes say how.
3. **Namespaces and assemblies that are not published,** DrHook's and those of Mercury's other projects: one commit for
   a project, when no other work on it is under way. Nobody outside names them, so neither waiting nor haste costs a
   user anything. For DrHook it is 158 files that declare the namespaces and 383 that name them, 143 of those under
   `poc/drhook-engine`, whose probes must still build.

*Done 2027-01-01, for Mercury:* its library, and in the same commit the namespaces and assemblies of its other projects,
its tests, benchmarks and examples. The library's new names had to be written in nearly all of those files anyway, and a
program in `SkyOmega.Mercury.Serving` no longer sees `Canyala.Mercury` without saying so. The installed tools' packages
keep their names until 2.0. DrHook's names are as they were.

**What keeps its name:**

- the commands, `drhook-mcp` and `drhook-worker` among them, and the MCP servers' and tools' names (`drhook_*`,
  `mercury_*`);
- the repository;
- the directories where stores are kept (`SkyOmega/stores`), since they are where people's data is;
- the directory where DrHook's server and its views meet (`SkyOmega/drhook` on macOS, `sky-omega/drhook` elsewhere),
  since both must look in the same place;
- every IRI in a store or an ontology.

### D7. Both names are reserved at nuget.org, for the owner Canyala

`Canyala.*`, which covers `Canyala.SkyOmega.*`, and `SkyOmega.*`, the name our tools have had since 1.13.0. Nobody else
can then publish under either.

### D8. General building blocks are not published (decided)

`SkyOmega.Bcl` moves into Mercury, as `Canyala.Mercury.Bcl`: a folder and a namespace in the library, with every type
internal. There is no package for it and no project.

It holds what .NET lacks and we needed: a list and an array with more than two billion elements, a bit vector as long,
and a hash. Code at that level is where .NET itself grows. The day it has its own, a package of ours that others have
built on is a burden to them and to us: the better part is in the platform, and the old one cannot be taken back.
Newtonsoft.Json is the known example. It was what everybody used, .NET then got `System.Text.Json`, and code all over
the world still carries both.

Kept inside, such a type is replaced by .NET's the day there is one, and nobody notices. What we publish is what only
we have: the store and its queries.

Only Mercury uses the library, for the perfect hash that finds its atoms, so nothing else loses it. Its tests move to
`Mercury.Tests`.

## Alternatives considered

1. **`SkyOmega.*` for everything, as today.** It costs nothing. It tells somebody who wants an RDF store that they are
   taking a part of something else, and it leaves no place for what Canyala makes beside Sky Omega. This was zbook's
   advice until 2027-01-01.
2. **`Canyala.SkyOmega.*` for everything.** It says who makes it, and still calls Mercury a part.
3. **Two incarnations of Mercury,** in two repositories and two namespaces. See D3.
4. **Mercury in a repository of its own, and Sky Omega using its package.** It is the clearest border, and it holds D2
   by force. Too early: see D5.

## Questions

- **Q1. What of `Mercury.Runtime`?** *Answered by Martin 2027-01-02:* it is dissolved, for D8's reason. As a package,
  its 22 public types would all be a promise. It held two things:
  - **what the store needs,** now in Mercury and internal: the file under each index, pooled buffers, the gate between
    processes, the guard on disk space, sparse files, temporary directories, the measure of memory;
  - **what the tools need,** now in `Mercury.Serving`, which all five tools use and which is not published: the line
    editor, the REPL session, the attach pipe, ports, the stores' directories, a tool's version.

  `Canyala.Mercury` and `Canyala.Mercury.Abstractions` are the two packages. `QuadStore` lost the two public
  constructors that took an `IBufferManager`, and has one with a logger and storage options in their place.
  `DrHook.Capture`, which is not published either, finds the stores' directory through `Mercury.Serving`.
- **Q2. Do the tools keep one version among them?** *Proposal:* yes, until a product needs to be released alone.
- **Q3. Who is named as the packages' author?** *Answered by Martin 2027-01-01:* Canyala, in one place,
  `Directory.Build.props`.
- **Q4. What holds D2 when nobody is looking?** *Proposal:* nothing now, since there is no project of Sky Omega's own to
  refer to. With the first one comes a check in CI.

## Consequences

- The library is two packages (Q1).
- Mercury gets a front door of its own: a name, a readme and a version that a stranger can judge it by.
- There are two version numbers to explain. `mercury --version` gives the release; the library's version is the
  package's.
- Documents that call Mercury and DrHook parts of Sky Omega are corrected as they are next changed. Articles and
  measurement records keep what they said.
- `SkyOmega` and `Canyala` stand side by side in the code from the library's renaming until 2.0.

## Measured

Read on zbook at `36dae4ef`, 2027-01-01. The commits: `git log --since=2026-10-01 --name-only` over the three library
directories, and of those the ones that also change `src/Mercury.{Mcp,Cli,Daemon,Serving,Hosting,Pruning,Solid}*` or
`src/DrHook*`. The files: those under `src/Mercury`, `src/Mercury.Abstractions`, `src/Mercury.Runtime` and
`src/SkyOmega.Bcl` that declare a namespace, and those anywhere in the code that contain `SkyOmega.Mercury` or
`SkyOmega.Bcl`. DrHook's were counted by sky-omega at `66470483`, over every tracked file, and again by zbook.
The references: every `ProjectReference` under `src`.

The renaming, on zbook: 656 files of code, every changed line the same but for the name. The solution builds without a
warning. Mercury's four test projects have 7,262 tests, with the 12 that came from `SkyOmega.Bcl`: none failed, and the
160 skipped are those that were skipped before. `DrHook.Capture`'s one test passed. `dotnet pack` gives
`Canyala.Mercury`, and the tools' packages under the names they had. Eight programs in `tools` and `poc` do not build,
and did not before.

The end of `Mercury.Runtime`, on zbook at `2711d065`, 2027-01-02: fifteen files moved, changed in their namespace,
usings and visibility alone. Read from the compiled library, Mercury has the same 31 public types, and the only public
change is `QuadStore`'s constructors. The solution builds without a warning. The same 7,262 tests: none failed, 160
skipped. `DrHook.Capture`'s one test passed. Of the programs in `tools` and `poc`, the nine that did not build before
are the nine that do not build now. `dotnet pack` gives `Canyala.Mercury`, which depends on
`Canyala.Mercury.Abstractions` and nothing else.

A program outside the repository, with one reference to `Canyala.Mercury` from those packages, wrote a store, opened it
again and read it with SPARQL. Two of our files were beside it. Tried on zbook alone.
