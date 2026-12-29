# Installation and Tools

A comprehensive guide to installing, updating, and managing the Mercury tool
suite. Covers install scripts, manual installation, platform-specific store
locations, port conventions, and troubleshooting.

> **Just want to get started?** The [Getting Started](getting-started.md)
> tutorial covers the quick-install happy path. This tutorial covers the full
> tool lifecycle.

---

## What Gets Installed

Mercury ships five .NET global tools:

| Command | Package ID | Description |
|---------|------------|-------------|
| `mercury` | `SkyOmega.Mercury.Cli` | Interactive SPARQL REPL with persistent store and HTTP endpoint |
| `mercury-mcp` | `SkyOmega.Mercury.Mcp` | MCP server for Claude with persistent store: the default store, or `--store <name>` |
| `mercuryd` | `SkyOmega.Mercury.Daemon` | One store served until it is stopped, as a service ([runbook](../operations/runbook-mercuryd-linux.md)) |
| `mercury-sparql` | `SkyOmega.Mercury.Cli.Sparql` | Batch SPARQL query tool for scripting |
| `mercury-turtle` | `SkyOmega.Mercury.Cli.Turtle` | Turtle validation, conversion, benchmarking |

All five are installed as .NET global tools via `dotnet tool install -g`.

---

## Installing a Release

This needs the [.NET SDK](https://dotnet.microsoft.com/download), version 10 or later, and nothing else: no code, no
build. Take the install script from the newest release, and ask it for `latest`:

```bash
# macOS / Linux
curl -sSfLO https://github.com/bemafred/sky-omega/releases/latest/download/install-tools.sh
bash install-tools.sh latest
```

```powershell
# Windows
curl.exe -sSfLO https://github.com/bemafred/sky-omega/releases/latest/download/install-tools.ps1
powershell -ExecutionPolicy Bypass -File install-tools.ps1 latest
```

For a certain version, give its number instead, as `1.13.0`. A prerelease is installed that way only. The versions are
on [the releases page](https://github.com/bemafred/sky-omega/releases).

The script downloads the version's packages, checks each against the release's `SHA256SUMS`, and installs or updates
all the tools. It refuses without the SDK and while a tool runs, as below, and does not go back to a lower version:
uninstall first for that. To update, run the same two commands again.

---

## Installing from Source

### Using the install script

The install script builds the solution, packs NuGet packages, and installs
(or updates) all the tools:

```bash
# macOS / Linux
./tools/install-tools.sh

# Windows (PowerShell)
.\tools\install-tools.ps1
```

### What the script does

1. Refuses, and changes nothing, without the .NET SDK, version 10 or later, and says where to get it.
   A runtime alone is not enough.
2. Refuses, and changes nothing, while a Sky Omega tool runs: an installed tool, or a program
   from this repository's `bin/`. It names each process and says how to stop it. An install would
   replace a running tool's files under it, and the running tool keeps its old version until it
   restarts, failing when it next loads a file that is gone.
3. Runs `dotnet pack SkyOmega.sln -c Release -o ./nupkg` to build and package
   all tool projects
4. For each tool package, runs `dotnet tool update -g`, which also installs a
   tool that is not there yet, with the version just packed and the local
   `nupkg/` directory as the only package source

### Manual installation

If you prefer to install manually, or need to install a single tool:

```bash
# Build and pack
dotnet pack SkyOmega.sln -c Release -o ./nupkg

# Install a specific tool
dotnet tool install -g SkyOmega.Mercury.Cli --prerelease --source ./nupkg
```

Replace `SkyOmega.Mercury.Cli` with any of the package IDs listed above.

---

## Updating Tools

To update to a release, stop the tools, then run its install script with `latest` or a version, as in
[the README](../../README.md#get-started).

To update from the code, stop the tools, pull, then re-run the install script:

```bash
git pull
./tools/install-tools.sh
```

Stop every Sky Omega tool first: disable `mercury` and `drhook` in Claude Code's `/mcp` (in every
session that runs them), stop `mercuryd`, and end any `mercury` or `drhook-viz-*` you started.
The script installs nothing while one runs; it names each, with how to stop it. Enable the MCP servers again after the install;
they start on the new version.

The script installs a tool that is missing and updates one with a lower version.
A tool that already has the version is left as it is.

To update a single tool manually:

```bash
dotnet pack SkyOmega.sln -c Release -o ./nupkg
dotnet tool update -g SkyOmega.Mercury.Cli --prerelease --source ./nupkg
```

---

## Uninstalling

Remove individual tools:

```bash
dotnet tool uninstall -g SkyOmega.Mercury.Cli
dotnet tool uninstall -g SkyOmega.Mercury.Cli.Sparql
dotnet tool uninstall -g SkyOmega.Mercury.Cli.Turtle
dotnet tool uninstall -g SkyOmega.Mercury.Mcp
```

This removes the commands but does not delete store data. See
[Store Locations](#store-locations) to locate and remove stored data.

---

## Store Locations

Each tool that uses a persistent store resolves its path via
`MercuryPaths.Store(name)`, which maps to the platform's local application data
directory:

| Platform | Base path | CLI store | MCP store |
|----------|-----------|-----------|-----------|
| macOS | `~/Library/SkyOmega/stores/` | `~/Library/SkyOmega/stores/cli/` | `~/Library/SkyOmega/stores/mcp/` |
| Linux | `~/.local/share/SkyOmega/stores/` | `~/.local/share/SkyOmega/stores/cli/` | `~/.local/share/SkyOmega/stores/mcp/` |
| Windows | `%LOCALAPPDATA%\SkyOmega\stores\` | `%LOCALAPPDATA%\SkyOmega\stores\cli\` | `%LOCALAPPDATA%\SkyOmega\stores\mcp\` |

On Linux, `$XDG_DATA_HOME` replaces `~/.local/share` when it is set.

The store directory is created automatically on first use. It contains
memory-mapped B+Tree indexes, an atom store, and a write-ahead log.

Each tool that takes a store takes it by its name, `--store <name>`, or by its path,
`-d <path>`, and every tool opens the same store by the same name:

```bash
mercury --store shared
mercury -d ./my-project-data
mercury-sparql -d ./my-project-data --query "..."
```

---

## Port Conventions

Tools that expose HTTP endpoints use these default ports:

| Tool | Default port | Endpoint |
|------|-------------|----------|
| `mercury-mcp` | 3030, the default store's; another store's server takes its own with `-p` | `http://localhost:3030/sparql` |
| `mercury` | 3031 | `http://localhost:3031/sparql` |
| `mercuryd` | 3032 | `http://localhost:3032/sparql`, or each `--listen` address |

Override the port with `--port` (or `-p`):

```bash
mercury -p 8080
```

Each of the three serves HTTPS, and no HTTP, when it is given a certificate and its key, each in a PEM file; the
endpoint is then `https://`. `mercury` and `mercury-mcp` listen on `localhost` alone, with or without one. The
[Linux runbook](../operations/runbook-mercuryd-linux.md#https-with-a-certificate) says what the files hold.

```bash
mercuryd --store shared --listen store.example.org --certificate certificate.pem --certificate-key key.pem
```

What `mercury --attach` attaches to is the server of a store, mercury-mcp or mercuryd, at the store's attach socket:
`<store>/mercury.sock` on Linux and macOS, the pipe `mercury-<full path of the store>` on Windows
([ADR-068](../adrs/mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md) D3).

| Command | Attaches to |
|------|-----------|
| `mercury --attach`, `mercury --attach mcp` | the server of the default store, `<stores>/mcp/` |
| `mercury --attach <name>`, `mercury --attach --store <name>` | the server of `<stores>/<name>/` |
| `mercury --attach -d <path>` | the server of the store at `<path>` |

A socket's path is at most 107 bytes on Linux and 103 on macOS, and a Windows
pipe's name at most 250 characters, so a store's full path at most 242: a server
whose socket or pipe would be longer fails at its start, and says so. On Windows
a server whose pipe name another server holds fails at its start too.

---

## Verifying Installation

### Version checks

```bash
mercury --version
mercury-sparql --version
mercury-turtle --version
mercury-mcp --version
mercuryd --version
```

Each command prints its version and exits.

### Store test

Verify the CLI can create and query a store:

```bash
mercury -m
```

At the `cli>` prompt, type:

```sparql
INSERT DATA { <http://example.org/test> <http://example.org/status> "ok" }
```

```sparql
SELECT * WHERE { ?s ?p ?o }
```

You should see one result. Type `:quit` to exit. The temporary store is deleted.

### HTTP health

While `mercury` is running, verify the HTTP endpoint from another terminal:

```bash
curl -s http://localhost:3031/sparql \
  -G --data-urlencode "query=ASK { ?s ?p ?o }"
```

A JSON response with `"boolean": true` (if data exists) or `"boolean": false`
(if the store is empty) confirms the endpoint is working.

---

## Troubleshooting

### Command not found

If `mercury` is not recognized after installation, the .NET tools directory is
not in your PATH.

**macOS:**

.NET's installer writes the directory as `~/.dotnet/tools` in `/etc/paths.d`, and zsh, the
shell of macOS, does not read the `~` there. Add the full path, and open a new terminal:

```bash
echo 'export PATH="$PATH:$HOME/.dotnet/tools"' >> ~/.zprofile
```

**Linux:**

With .NET from `dotnet-install.sh`, nothing is added to your PATH. Put both lines in
`~/.profile`, and log in again:

```bash
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"
```

Without `DOTNET_ROOT`, a tool that is found ends with `You must install .NET to run this
application.` See the [Linux .NET runbook](../operations/runbook-linux-dotnet-runtime.md).

**Windows:**

`dotnet` adds `%USERPROFILE%\.dotnet\tools` to your PATH the first time it runs. A terminal
that was open before does not see it: open a new one.

### `Internal CLR error. (0x80131506)` on Linux

The process dies with `Fatal error. Internal CLR error. (0x80131506)` and exit
code 134, intermittently. It happens during `dotnet pack` in the install
script, in a test host, or in a running tool. It means the .NET runtime is a
distribution build that links the system `libunwind`, such as Ubuntu's
`dotnet-runtime-10.0`. Switch to Microsoft's build, set `PATH` and
`DOTNET_ROOT`, and reinstall the tools. The steps are in the
[Linux .NET runbook](../operations/runbook-linux-dotnet-runtime.md).

### Port conflicts

If Mercury fails to start with a port error, another process is using the
default port:

```bash
# Check what's using port 3031
lsof -i :3031    # macOS/Linux
netstat -ano | findstr 3031   # Windows
```

Use `--port` to pick a different port, or `--no-http` to disable the HTTP
endpoint entirely:

```bash
mercury --port 9090
mercury --no-http
```

### Store permissions

If Mercury fails to open a store, check directory permissions:

```bash
STORES=~/Library/SkyOmega/stores         # macOS
# STORES=~/.local/share/SkyOmega/stores  # Linux
ls -la "$STORES/cli/"
```

The store directory and its contents must be readable and writable by your user.

### Stale store after upgrade

If Mercury fails to open a store after a major upgrade, the store format may
have changed. Back up the old store and start fresh:

```bash
STORES=~/Library/SkyOmega/stores         # macOS
# STORES=~/.local/share/SkyOmega/stores  # Linux
mv "$STORES/cli/" "$STORES/cli-backup/"
mercury   # creates a fresh store
```

---

## See Also

- [Getting Started](getting-started.md) -- quick-start walkthrough
- [Mercury CLI](mercury-cli.md) -- interactive REPL reference
- [Mercury SPARQL CLI](mercury-sparql-cli.md) -- batch queries and scripting
- [Mercury Turtle CLI](mercury-turtle-cli.md) -- validation and conversion
- [Mercury MCP Server](mercury-mcp.md) -- Claude integration
