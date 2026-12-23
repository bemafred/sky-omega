# ADR-012: Releases on GitHub — One Version, One Build

**Status:** Accepted — 2026-12-23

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

1. **A release is a GitHub release of one version:** the eight tool packages, `SHA256SUMS`, and the notes in
   `docs/releases`. The packages are for .NET 10 and run on .NET 11 where it is installed. One set serves every
   platform.
2. **A tag starts it.** `v1.12.0` is pushed on the release commit, on Martin's word, as a push to main is. The workflow
   refuses a tag that is not the version in `Directory.Build.props`, a commit that is not on main or whose CI is not
   green, and a version without notes.
3. **Built once, tried everywhere, then published.** One job packs, with an SDK version it names. The six platforms, and
   Linux x64 with .NET 10 alone, install those same packages. There each tool gives its version, `mercury-mcp` writes
   and reads a store, and `drhook-mcp` debugs a target. Only when all pass is the release published. Started by hand,
   the workflow does all this and publishes nothing.
4. **A published release does not change.** GitHub's
   [immutable releases](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases) are
   turned on for the repository: the files and the tag are locked, and GitHub signs a record of the tag, the commit and
   the files. A mistake gets a new version.
5. **Every package version is exact**, in the projects that are packed. A newer one is a commit.
6. **Between releases main has a version of its own:** `1.12.0-dev` after 1.11.0. The release commit takes the suffix
   away. An install from main can then not be taken for the release. A second install from main still needs a higher
   number, as today: `1.12.0-dev.2`.
7. **`install-tools` takes a version.** With one, it fetches that release, checks it against `SHA256SUMS` and installs
   it. Without one, it builds, as today. Either way it refuses while a tool runs, and installs exactly the version it
   has from its own directory alone (`--source`, not `--add-source`).

## Not chosen

- **GitHub's package registry:** it asks for
  [a token](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry)
  even to install a public package.
- **nuget.org:** the shortest install for others, and it would hold our names. But a version there cannot be taken back,
  and nobody has asked for it. It can be added to the same workflow later.
- **Programs that need no .NET installed:** eight tools for seven platforms, each with a runtime of its own to keep
  patched. Every machine we know of has .NET.

## Steps

1. `install-tools` with `--source` and the exact version. It depends on nothing else here, so it can come at once.
   Then exact package versions, and `README.md` in the packages.
2. The workflow, started by hand until it passes.
3. `install-tools` with a version, tried on elite, which then needs no build.
4. The first release, on Martin's word.

The rest comes after ADR-011's revision, so the first release runs on .NET 11. C# 15 comes after elite has installed
a release.

## Measured

- `drhook-mcp` packed on Linux arm64 and installed from that one package on macOS arm64, Linux arm64 and Windows arm64
  (sky-omega, 2026-12-23): launch, step, locals, attach, detach and snapshot work. A quarantine mark set by hand on the
  package, as macOS sets it on a download, did not follow to the installed files, and the tool ran.
- The same package on Linux x64 (zbook, 2026-12-23), installed with `--source`: all of that works, with both .NETs
  installed, against targets on 10.0.16 and on 11.0.1, and with .NET 10 alone. Not tried: Windows x64, macOS x64, and
  Linux with musl.
- Packages made with SDK 11 install with SDK 10, and `mercury` runs from them (zbook, 2026-12-22).
- SDK 10 and SDK 11 both have `--source` for installs, "Replace all NuGet package sources".
