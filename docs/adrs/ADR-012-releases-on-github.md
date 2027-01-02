# ADR-012: Releases on GitHub — One Version, One Build

**Status:** Completed — 2026-12-28; amendment accepted — 2027-01-01, not built: the library on nuget.org

**Revised 2026-12-24,** proposed and accepted by Martin the same day: the work goes to `develop`, main holds releases
only, and a prerelease can be made from `develop` (decisions 2, 3, 4 and 6). Later that day Martin made `develop` the
default branch (decision 6).

## Context

Sky Omega is installed by building it: clone, `tools/install-tools.sh`. That needs the repository's SDK on every machine
that runs a tool. With C# 15 elite can no longer build it ([ADR-011](ADR-011-dotnet-11-sdk-builds-for-dotnet-10.md)),
and installations outside our own machines build it from source today, tests and all.

Martin, 2026-12-23: "providing releases on GitHub is something that we ought to provide, elite forces us to when we
start using C# 15 and that is a good thing, not something to avoid."

What stands in the way today:

- **One version is several builds.** zbook runs 1.11.0 from `82cf7cbd`, elite 1.11.0 from `de43de21`. The number says
  the same, and an install is skipped when the number is the same.
- **One commit is several packages.** dbgshim (`9.0.*`), `Microsoft.Diagnostics.NETCore.Client` (`0.2.*`) and Roslyn
  (`4.11.*`) are whatever is newest on the day of the build.
- **An install can take someone else's package.** `install-tools` adds our directory to nuget.org's packages and takes
  the highest version of our name in either. A package published there under our name with a higher number would be
  installed. The installs so far took ours.
- `dotnet pack` fails unless told not to look for `README.md`, which is named and not included (`NU5039`).

## Decision

1. **A release is a GitHub release of one version:** the eight tool packages, the two install scripts, `SHA256SUMS`,
   and the notes in `docs/releases`. The packages are for .NET 10 and run on .NET 11 where it is installed. One set
   serves every platform.
2. **A tag starts it,** pushed on Martin's word. On main, `v1.13.0` makes the release. On `develop`,
   `v1.13.0-preview.1` makes a prerelease: the packages of what 1.13.0 will be, marked on GitHub as a prerelease, with
   no notes of its own.
   The workflow refuses a tag that does not fit the version in `Directory.Build.props`, a commit that is not on the
   tag's branch or whose CI there is not green, and a release without notes.
3. **Built once, tried everywhere, then published.** One job packs, with an SDK version it names. The six platforms, and
   Linux x64 with .NET 10 alone, install those same packages with the install script beside them. There each tool gives
   its version, `mercury-mcp` writes and reads a store, and `drhook-mcp` debugs a target. Only when all pass is the
   release or prerelease published.
4. **A published release does not change.** GitHub's
   [immutable releases](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases) are
   turned on for the repository: the files and the tag are locked, and GitHub signs a record of the tag, the commit and
   the files. That holds for a prerelease too. A mistake gets a new version.
5. **Every package version is exact**, in the projects that are packed. A newer one is a commit.
6. **The work goes to `develop`, and main holds releases only.** CI runs on both. The release commit is made on
   `develop`, and main is moved forward to it: the same commit, not a merge, so what is tagged is what was tested.
   `develop` is the repository's default branch: who builds from the code is a developer, and who only uses the tools
   installs a release. A fix that cannot wait for `develop` is made and released on main, and merged into `develop`.
   `develop` has a version of its own, the next one: the first commit after 1.13.0 says `1.14.0-preview`. An install
   from there can then not be taken for a release, and every step is upwards: 1.13.0, 1.14.0-preview, 1.14.0-preview.1,
   1.14.0. A second install built from `develop` still needs a higher number, as today; a prerelease has one.
7. **`install-tools` takes a version.** With one, it fetches that release, checks it against `SHA256SUMS` and installs
   it. It needs no code for that, so a client takes the script alone, from the release. Without one, it builds, as
   today. Either way it needs the .NET SDK, which `dotnet tool` is part of, and says so when there is none; it refuses
   while a tool runs, and installs exactly the version it has from its own directory alone (`--source`, not
   `--add-source`).

## Not chosen

- **GitHub's package registry:** it asks for
  [a token](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry)
  even to install a public package.
- **nuget.org:** the shortest install for others, and it would hold our names. But a version there cannot be taken back,
  and nobody has asked for it. It can be added to the same workflow later. *2026-12-30: it is asked for now, for the
  libraries; see the proposed amendment below.*
- **A prerelease started by hand on GitHub,** which could number it by itself. GitHub does not let a workflow
  [make a tag](https://docs.github.com/en/rest/releases/releases#create-a-release) on a commit whose workflow files
  differ from the default branch's, which ruled it out while that was main. Now it could be done, but a release starts
  with a tag as well, and one way for both is less to keep right.
- **Programs that need no .NET installed:** eight tools for seven platforms, each with a runtime of its own to keep
  patched. Every machine we know of has .NET.

## Steps

1. `install-tools` with `--source` and the exact version. It depends on nothing else here, so it can come at once.
   Then exact package versions, and `README.md` in the packages. *Done 2026-12-23 (`5e07dd89`, `7f045990`).*
2. `develop`, and the workflow: `.github/workflows/release.yml`, which tries the packages with `tools/try-tools.cs`. The
   first prerelease, `v1.13.0-preview.1`, shows that it works. Immutable releases are turned on since 2026-12-24.
   *Done 2026-12-24: published by run 51536415162, four minutes after its tag.*
3. `install-tools` with a version, tried on elite with a prerelease: elite then needs no build.
   *Done 2026-12-26: Martin installed `1.13.0-preview.2` on elite with the script alone. The script had refused while
   mercuryd ran, but its message was too easy to misread; it now leads with the tool's name and says how to stop that
   one.*
4. The first release, on Martin's word. From then on `install-tools latest` finds it (Martin, 2026-12-26), and the
   README names `latest` instead of a version.
   *Done 2026-12-28: 1.13.0, published by run 52217994225 from `009705eb`. On zbook the README's commands installed it
   in a home directory of its own.*

The rest comes after ADR-011's revision, so the first release runs on .NET 11. C# 15 comes after elite has installed
a release.

## Amendment (accepted 2027-01-01): the libraries as packages, and nuget.org

**Accepted by Martin 2027-01-01,** with the proposals in its questions. Not built yet. The direction is his,
given on 2026-12-30: Mercury is to be had from nuget.org, for a program that embeds it. zbook wrote this down.

**Revised 2027-01-01,** before that: the names, the library's own version and the prefixes follow
[ADR-013](ADR-013-products-and-sky-omega.md).

### Why

A release holds the tools. Somebody who wants Mercury inside a program of their own has nothing to reference: no
release has the library, and "Not chosen" left nuget.org out because nobody had asked.

Now somebody does. Dialog ([Mira ADR-005](Mira/ADR-005-messages-between-participants-kept-in-a-store.md)) is to be
built on Mercury as an application that embeds it. Wherever Dialog lives, it shows the need: nothing uses Mercury as
a package today. Some projects here already use its public types alone, through a project reference
(`Mercury.Serving`, and through it `mercury` and `mercuryd`; `DrHook.Capture`; the examples). Others may see its
internals (`Mercury.Solid`, `Mercury.Pruning`, the two tool libraries, `mercury-mcp`, the tests and benchmarks).

### Decisions

- **A1. The libraries a program needs to embed Mercury are part of a release:** `Canyala.Mercury`, and the one it rests
  on, `Canyala.Mercury.Abstractions`. `SkyOmega.Bcl` and `Mercury.Runtime` are not published: what Mercury used of them
  is inside it (ADR-013, D8 and Q1). They get these names before they are first published. They are packed in the same
  job as the tools, with a version of their own (A9), and are in `SHA256SUMS`. No other library is published until
  somebody needs it.
- **A2. Each of them depends on the others at exactly its own version.** They are one thing in more than one file. A mix
  of versions is not something we build or test.
- **A3. One build, two places.** The release is published on GitHub as today, after every platform has tried the
  packages. Then the same files go to nuget.org. The GitHub release stays the record, with the checksums; nuget.org
  is where `dotnet add package` finds them. If the second step fails, the release stands and the step is run again.
- **A4. The libraries are tried as the tools are.** Before anything is published, each platform builds a program
  that is not part of this repository and follows none of its build rules, with one reference to `Canyala.Mercury`
  from the packages just made. It writes a store and reads it back.
- **A5. The workflow publishes without a stored key.** nuget.org's trusted publishing gives the workflow a key that
  lasts an hour, on the strength of GitHub's statement of which repository and which workflow file is running. No
  secret is kept in the repository. Only the job that publishes may ask for that statement.
- **A6. A package says what it is.** Each has its own description, a short readme of its own (what it is, a few
  lines of use, where the rest is), the repository's address, the licence and an icon.
- **A7. Our names are reserved.** The prefixes `Canyala.*` and `SkyOmega.*` are applied for at nuget.org, for the
  organization Canyala, so that nobody else can publish under them. The second also closes, for good, the risk in this
  ADR's Context: a package of somebody else's under one of our tools' names.
- **A8. A tag still starts it, on Martin's word.** What a tag sets going is larger now, and one part of it cannot be
  taken back: a version on nuget.org can be hidden from search but not removed, and a name once used stays used.
- **A9. The libraries have a version of their own,** from `1.0.0` (ADR-013, D4). It is written in one place, as the
  tools' is in `Directory.Build.props`. Decision 1's "one version" is then the tools', and a release's notes name the
  library's beside it. The place is `src/PublishedLibrary.props`. A tag gives a build only the prerelease's number,
  which goes after `-preview` in both versions. After a release the library's stays as it is until the library
  changes: the first change gives it a new one, with `-preview` until the release that publishes it. A version at
  nuget.org stays as it is, so a release whose libraries are unchanged publishes none, and one whose libraries have
  changed must have a new number for them; see Q7.

### Questions

- **Q1. Do prereleases go to nuget.org?** *Proposal:* yes. `1.0.0-preview.1` is a prerelease to nuget.org too, and is
  not offered unless asked for. It is how the project outside uses what is on `develop` before a release. The cost:
  every preview stays there.
- **Q2. A package for each library, or one that holds them all?** *Proposal:* one each, as the build gives them. One
  package would need the packing bent to carry other projects' files, and would hide what A2 states.
- **Q3. What do the public types promise?** *Proposal:* a preview promises nothing. From the first release on
  nuget.org, a change that breaks a public type of the libraries is a new major version, and
  [ADR-003](ADR-003-mercury-encapsulation-and-api-surface.md)'s list of public types is what is counted.
- **Q4. Do the tools go to nuget.org as well?** Not by this amendment. `install-tools` installs from its own
  directory alone, and that stays. With the prefix reserved, the tools could follow later without a new risk.
- **Q6. Is the program of A4 Dialog?** Dialog is a component of this repository
  ([Mira ADR-005](Mira/ADR-005-messages-between-participants-kept-in-a-store.md), Proposed) and uses Mercury's
  public types alone. *Proposal:* at a release it is built with package references in place of its project
  references, and that build is A4's program. Until Dialog exists, A4's program is a few lines. Not tried.
- **Q5. Can a debugger step into Mercury from the package?** As packed today, no. The package holds the library and
  no symbols: no project sets how symbols are written, so the build puts them in a file of their own, and the pack
  leaves that file out. The library names it by its path on the machine that built it. DrHook looks for symbols in
  the library, beside it and at that path, and finds none; other debuggers fare the same unless given symbols from
  elsewhere. Mercury's frames then have no file and no line, and a breakpoint set in one of its source files does not
  bind (sky-omega, 2026-12-30, from the package's contents and DrHook's code; not tried in a running program).
  *Proposal:* the libraries carry their symbols inside them. Every debugger then finds them with no server to
  ask, DrHook as it is today among them. The cost, measured on zbook: `SkyOmega.Mercury.dll` grows from 1,013 KB to
  1,187 KB, and its package from 390 KB to 564 KB. *The other way:* a symbol package beside each package at
  nuget.org, which keeps the libraries small, is fetched by debuggers set up to ask nuget.org, and is not fetched by
  DrHook. *Not answered by either:* showing Mercury's source text. The symbols name files by the building machine's
  paths, and DrHook reads source from the disk of the machine it shows it on.
- **Q7. How does the workflow know that the libraries have changed?** *Proposal:* it compares their source with the
  commit that published their version last, and refuses the tag when they differ under the same number. A prerelease
  takes its number from the release's tag: `v1.14.0-preview.2` gives `1.0.0-preview.2`. *Built 2027-01-02:* the commit
  is that of the GitHub release which has the library at that version. Its sources, its icon and the build rules in
  `Directory.Build.props` are compared, without the line that says the tools' version.

### Steps

1. Martin's part, since it is his account: an account at nuget.org, the application for the prefixes, and the trusted
   publishing policy that names this repository and `release.yml`. *2027-01-01: the account and the organization Canyala
   are there, and the prefixes are applied for. The policy comes with step 3.*
2. The libraries' new names (ADR-013, D6): *done 2027-01-01.* The end of `Mercury.Runtime` (ADR-013, Q1), before any
   version goes to nuget.org, since a name once used there stays used: *done 2027-01-02.* Then A2 and A6 in the
   projects, with the symbols inside the libraries (Q5): *done 2027-01-02, in `src/PublishedLibrary.props`.* Then A1,
   A4, A9 and Q7 in the workflow, with `tools/try-library.cs`: *done 2027-01-02.* `v1.14.0-preview.2` is the first
   prerelease with the libraries, as `1.0.0-preview.2`, on GitHub. Nothing has gone to nuget.org yet. After it, the
   packages also have the help texts an editor shows (A6). A public member without one stops the build, except a
   record's parameters, which the compiler does not report.
3. A3 and A5 in the workflow. The first push is a prerelease.
4. The README and the API document say how to reference Mercury from a program, with the `using` lines.

### Tried

On zbook, 2026-12-30, at `dc91f280`: `dotnet pack` of the four projects gave four packages at `1.14.0-preview`,
without a warning. A console project in a directory outside the repository, with a `nuget.config` naming only the
folder that held them and one reference to `SkyOmega.Mercury`, built with 0 warnings. It made a store, inserted two
resources into a named graph and found one by a property path. What it met as a stranger: a row's values are RDF
terms as text (`<urn:example:m2>`, and `"An answer"` with its quotes), and the API document shows no `using` lines.

Read, not tried: [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) and
[prefix reservation](https://learn.microsoft.com/en-us/nuget/nuget-org/id-prefix-reservation) at nuget.org. The
reservation is applied for by e-mail and looks at whether a package names its author, its licence and an icon. That
a version cannot be removed is as this ADR already had it; it was not looked up again.

## Measured

- `drhook-mcp` packed on Linux arm64 and installed from that one package on macOS arm64, Linux arm64 and Windows arm64
  (sky-omega, 2026-12-23): launch, step, locals, attach, detach and snapshot work. A quarantine mark set by hand on the
  package, as macOS sets it on a download, did not follow to the installed files, and the tool ran.
- The same package on Linux x64 (zbook, 2026-12-23), installed with `--source`: all of that works, with both .NETs
  installed, against targets on 10.0.16 and on 11.0.1, and with .NET 10 alone. Not tried: Windows x64, macOS x64, and
  Linux with musl.
- Packages made with SDK 11 install with SDK 10, and `mercury` runs from them (zbook, 2026-12-22).
- SDK 10 and SDK 11 both have `--source` for installs, "Replace all NuGet package sources".
