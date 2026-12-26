<div align="center">
  <img src="docs/assets/edgar-badge.svg" alt="Edgar" width="200">
</div>

# Sky Omega

*A home for AI & Shared Knowledge*

Your AI assistants are brilliant and homeless. Every conversation starts from nothing, and what they learned is gone
when the window closes.

Sky Omega gives them a place to stay: a memory on your own computer, in an open format, that any assistant you trust
can use. Switch models or providers, and the knowledge stays.

You tell Claude something once:

> **You:** Remember in Mercury: we chose PostgreSQL over SQLite for the orders service, because several workers write
> at the same time.

Later, in a new conversation:

> **You:** Why did we choose PostgreSQL for the orders service?
>
> **Claude:** The Mercury memory has a recorded decision. Its rationale is that several workers write to the orders
> database concurrently, and SQLite's single-writer model fits that poorly.

## What you get

- **Mercury is the memory.** It keeps facts and how they connect, and when each was remembered and forgotten.
- **DrHook is eyes on running code.** Your assistant can stop a running .NET program, step through it and read its
  variables, instead of guessing from the source.

Both are free and open source, and run on macOS, Linux and Windows. They plug into Claude Code, Codex, and other
assistants that can use MCP servers.

## Get started

You need the .NET SDK, version 10 or later. On Windows and macOS, take it from
[Microsoft's download page](https://dotnet.microsoft.com/download). On Linux, follow steps 1 and 2 of
[our Linux page](docs/operations/runbook-linux-dotnet-runtime.md#1-install-microsofts-sdk), and log in again: they
install Microsoft's .NET, as your distribution's can crash, and set `PATH` and `DOTNET_ROOT`, which the tools need.

**1. Install the tools.** On macOS or Linux:

```bash
curl -sSfLO https://github.com/bemafred/sky-omega/releases/download/v1.13.0-preview.2/install-tools.sh
bash install-tools.sh 1.13.0-preview.2
```

On Windows:

```powershell
curl.exe -sSfLO https://github.com/bemafred/sky-omega/releases/download/v1.13.0-preview.2/install-tools.ps1
powershell -ExecutionPolicy Bypass -File install-tools.ps1 1.13.0-preview.2
```

This is a prerelease; there is no full release here yet. Newer versions are on the
[releases page](https://github.com/bemafred/sky-omega/releases).

To update later, run the same two commands with the new version. The tools must not be running then. If any is, the
script installs nothing, and tells you which one and how to stop it.

**2. Let your terminal find them.** .NET puts its tools in a folder of its own, `.dotnet/tools` in your home folder.

- **Windows:** .NET has already added it. Open a new terminal.
- **macOS:** add it yourself with this line, then open a new terminal:

  ```bash
  echo 'export PATH="$PATH:$HOME/.dotnet/tools"' >> ~/.zprofile
  ```

- **Linux:** the Linux page's step 2 has added it.

`mercury --version` tells you that it works.

**3. Connect Claude Code:**

```bash
claude mcp add --transport stdio --scope user mercury -- mercury-mcp
claude mcp add --transport stdio --scope user drhook -- drhook-mcp
```

**4. Start a new Claude Code session**, and ask it to remember something in Mercury.

To look into the memory yourself, run `mercury --attach` while Claude Code is open, and ask it for everything:

```sparql
SELECT * WHERE { ?s ?p ?o }
```

## Where to go next

| You want to | Read |
|---|---|
| Learn Mercury in 30 minutes | [Getting Started](docs/tutorials/getting-started.md) |
| Give Claude a memory that works well | [Mercury MCP](docs/tutorials/mercury-mcp.md), then [MERCURY.md](MERCURY.md) |
| Debug a .NET program with your assistant | [DRHOOK.md](DRHOOK.md) |
| Update, move or remove the tools, or find your data | [Installation and Tools](docs/tutorials/installation-and-tools.md) |
| Use Mercury inside your own .NET program | [Embedding Mercury](docs/tutorials/embedding-mercury.md) |
| Know the ideas behind it | [Sky Omega, the why and the how](docs/architecture/narratives/sky-omega-convergence.md) |
| Have it explained without a line of code | [The Collected Poems of Kjell Silverstein](docs/poetry/kjell-silverstein-collected.md) |
| Contribute | [CONTRIBUTING.md](CONTRIBUTING.md) |

**If you're an AI assistant, start with [AI.md](AI.md).**

## How far it has come

**Mercury works, and is in daily use.** It is a complete SPARQL 1.1 database, written in C# with nothing but .NET
itself. It passes every SPARQL 1.1 and RDF 1.1 test we run from W3C, the body that sets those standards; the newer
RDF 1.2 is only partly read yet. In its mode for large, read-only data, it loaded all of Wikidata, 21.3 billion facts,
on one laptop in [24 hours](docs/validations/cycle10-phase3-r4-21b-2026-05-12.md).

**DrHook works, and is under active development.** It is a debugger made for an AI to use, on every platform above.

**The rest is a plan.** Sky Omega is meant to become an assistant of its own, with Mercury as its memory: one part to
reason, one to coordinate, one to meet you, and one to run language models locally. None of those is built yet. The
[roadmap](docs/roadmap/cognitive-layers.md) describes them.

Every change is tested on macOS, Linux and Windows, on both arm64 and x64. The numbers, with how they were measured,
are in [STATISTICS.md](STATISTICS.md); what each version brought is in [CHANGELOG.md](CHANGELOG.md); and why things
are the way they are is in the [decision records](docs/adrs/).

## Build it yourself

```bash
git clone --recurse-submodules https://github.com/bemafred/sky-omega.git
cd sky-omega
dotnet build SkyOmega.sln
dotnet test
```

`dotnet test` runs everything and takes a while. The W3C tests alone take seconds:

```bash
dotnet test --project tests/Mercury.Tests --filter "FullyQualifiedName~W3C"
```

`./tools/install-tools.sh` installs the tools from what you built, or `.\tools\install-tools.ps1` on Windows. With
.NET SDK 11, the tests also need the .NET 10 runtime.

## Related

- [sky-omega-public](https://github.com/bemafred/sky-omega-public): the concepts, the method and the stories
- [grammar-meta-standard](https://github.com/canyala/grammar-meta-standard): formal grammars for languages and their versions

Sky Omega is [MIT licensed](LICENSE). Contributions to its costs are [welcome, never required](FUNDING.md).
