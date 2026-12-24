#!/usr/bin/env bash
set -euo pipefail

# Install Sky Omega tools as .NET global tools from local source.
# Usage: ./tools/install-tools.sh

SCRIPT_DIR="$(cd "$(dirname "$0")/.." && pwd -P)"
NUPKG_DIR="$SCRIPT_DIR/nupkg"
TOOLS_STORE="$HOME/.dotnet/tools/.store/skyomega."

# The build, and `dotnet tool` itself, come with the .NET SDK: a runtime alone has neither. global.json says which SDKs
# do, so dotnet is asked there.
if ! (cd "$SCRIPT_DIR" && dotnet --version) > /dev/null 2>&1; then
    echo "Sky Omega's tools are built and installed with the .NET SDK, version 10 or later. It was not found:"
    if command -v dotnet > /dev/null; then
        sdks=$(dotnet --list-sdks)
        echo "$(command -v dotnet) has ${sdks:-no SDK, only a runtime}"
    else
        echo "there is no dotnet on the PATH."
    fi
    cat <<'EOF'
Get it from https://dotnet.microsoft.com/download. On Linux take Microsoft's own build, with dotnet-install.sh, and not
the distribution's package: docs/operations/runbook-linux-dotnet-runtime.md says how, and why.
Nothing was cleaned, built or installed.
EOF
    exit 1
fi

# The install replaces the files of the tools it installs, and the clean below deletes this repository's build output
# (bin/). A process running from either keeps its old version until it restarts, and fails when it next loads a file
# that is gone. So the install refuses while one runs, and names each: by the files each process has open, read from
# /proc/<pid>/maps on Linux and from lsof on macOS.
if [ -d /proc/self ]; then
    running=$(for maps in /proc/[0-9]*/maps; do
        if awk -v store="$TOOLS_STORE" -v repo="$SCRIPT_DIR/" '
            index($0, "/") { n = substr($0, index($0, "/"))
                             if (index(n, store) == 1 || (index(n, repo) == 1 && index(n, "/bin/"))) { found = 1; exit } }
            END { exit !found }' "$maps" 2>/dev/null; then
            pid=${maps#/proc/}; echo "${pid%/maps}"
        fi
    done)
else
    running=$(lsof -n -P -F pfn 2>/dev/null | awk -v store="$TOOLS_STORE" -v repo="$SCRIPT_DIR/" '
        /^p/ { pid = substr($0, 2) }
        /^f/ { fd = substr($0, 2) }
        /^n/ && fd != "cwd" { n = substr($0, 2)
                              if (index(n, store) == 1 || (index(n, repo) == 1 && index(n, "/bin/"))) print pid }' | sort -u)
fi
if [ -n "$running" ]; then
    echo "Sky Omega tools are running. The install would replace their files, or its clean delete them, under them:"
    for pid in $running; do echo "  $pid  $(ps -o command= -p "$pid")"; done
    cat <<'EOF'
A running tool keeps its old version until it restarts, and fails when it next loads a file that is gone.
Stop each one, then run the install again:
  mercury-mcp, drhook-mcp and its drhook-worker: disable the server in Claude Code's /mcp, in every session that
    runs it, and enable it after the install.
  mercuryd: stop it (as a service, sudo systemctl stop mercuryd), and start it after the install.
  mercury, mercury-sparql, mercury-turtle, drhook-viz-tui, drhook-viz-console, a test run: end it.
Nothing was cleaned, built or installed.
EOF
    exit 1
fi

echo "Building and packing Sky Omega tools..."
# Clean both configurations: out-of-solution ProjectReferences (the legacy VSTest
# integration target) can leave stale Debug obj/ state that breaks subsequent
# Release builds with CS0006 "ref/*.dll could not be found".
dotnet clean "$SCRIPT_DIR/SkyOmega.sln" -c Release -v quiet
dotnet clean "$SCRIPT_DIR/SkyOmega.sln" -c Debug   -v quiet
# -m:1 serializes project builds — avoids the ref-assembly race on cold builds.
dotnet build "$SCRIPT_DIR/SkyOmega.sln" -c Release -m:1
dotnet pack "$SCRIPT_DIR/SkyOmega.sln" -c Release --no-build -o "$NUPKG_DIR"

echo ""
echo "Installing tools..."

# The version just packed, from this directory alone (ADR-012). With nuget.org among the sources, a package there under
# one of these names with a higher version would be installed. An update also installs a tool that is not there yet.
version=$(dotnet msbuild "$SCRIPT_DIR/Directory.Build.props" -getProperty:Version)

for pkg in SkyOmega.Mercury.Cli SkyOmega.Mercury.Cli.Sparql \
           SkyOmega.Mercury.Cli.Turtle SkyOmega.Mercury.Mcp \
           SkyOmega.Mercury.Daemon \
           SkyOmega.DrHook.Mcp SkyOmega.DrHook.Viz.Tui \
           SkyOmega.DrHook.Viz.Console; do
    echo "  $pkg"
    dotnet tool update -g "$pkg" --version "$version" --source "$NUPKG_DIR"
done

echo ""
echo "Done. Available commands:"
echo "  mercury         - SPARQL CLI with persistent store"
echo "  mercury-sparql  - SPARQL query engine demo"
echo "  mercury-turtle  - Turtle parser demo"
echo "  mercury-mcp     - MCP server for Claude"
echo "  mercuryd        - One store served until it is stopped, as a service"
echo "  drhook-mcp      - MCP server for .NET runtime inspection"
echo "  drhook-viz-tui  - Full-screen dashboard of the live debug session"
echo "  drhook-viz-console - Tail of the live debug session as text"
