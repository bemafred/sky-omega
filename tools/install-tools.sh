#!/usr/bin/env bash
set -euo pipefail

# Install Sky Omega tools as .NET global tools from local source.
# Usage: ./tools/install-tools.sh

SCRIPT_DIR="$(cd "$(dirname "$0")/.." && pwd)"
NUPKG_DIR="$SCRIPT_DIR/nupkg"

echo "Building and packing Sky Omega tools..."
# Clean both configurations: out-of-solution ProjectReferences (the legacy VSTest
# integration target) can leave stale Debug obj/ state that breaks subsequent
# Release builds with CS0006 "ref/*.dll could not be found".
dotnet clean "$SCRIPT_DIR/SkyOmega.sln" -c Release -v quiet
dotnet clean "$SCRIPT_DIR/SkyOmega.sln" -c Debug   -v quiet
# -m:1 serializes project builds — avoids the ref-assembly race on cold builds.
dotnet build "$SCRIPT_DIR/SkyOmega.sln" -c Release -m:1
dotnet pack "$SCRIPT_DIR/SkyOmega.sln" -c Release --no-build -o "$NUPKG_DIR" -p:PackageReadmeFile=""

echo ""
echo "Installing tools..."

for pkg in SkyOmega.Mercury.Cli SkyOmega.Mercury.Cli.Sparql \
           SkyOmega.Mercury.Cli.Turtle SkyOmega.Mercury.Mcp \
           SkyOmega.Mercury.Daemon \
           SkyOmega.DrHook.Mcp SkyOmega.DrHook.Viz.Tui \
           SkyOmega.DrHook.Viz.Console; do
    echo "  $pkg"
    dotnet tool install -g "$pkg" --prerelease --add-source "$NUPKG_DIR" 2>/dev/null \
        || dotnet tool update -g "$pkg" --prerelease --add-source "$NUPKG_DIR"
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
