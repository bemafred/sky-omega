#!/usr/bin/env bash
set -euo pipefail

# Install Sky Omega tools as .NET global tools.
# Usage: ./tools/install-tools.sh             builds the code this script is in, and installs that
#        bash install-tools.sh 1.13.0         installs that version from GitHub, a release or a prerelease (ADR-012);
#                                             it needs no code, so a copy of this script alone will do
#        bash install-tools.sh latest         installs the newest release; a prerelease is installed by its version
# A second argument is a URL to take the version's files from, instead of GitHub: the release workflow tries them so,
# before it publishes them.

version="${1:-}"
if [ "$version" = latest ]; then
    # GitHub answers with the address of the newest release, which ends with its tag; a prerelease is never that one.
    newest=$(curl -sSfL --retry 3 -o /dev/null -w '%{url_effective}' https://github.com/bemafred/sky-omega/releases/latest) || newest=""
    case "$newest" in
        */releases/tag/v*) version="${newest##*/v}" ;;
        *)  echo "GitHub names no latest release. The versions, prereleases too, are on"
            echo "https://github.com/bemafred/sky-omega/releases; give one of them instead. Nothing was installed."
            exit 1 ;;
    esac
fi
from="${2:-https://github.com/bemafred/sky-omega/releases/download/v$version}"
TOOLS_STORE="$HOME/.dotnet/tools/.store/skyomega."
packages="SkyOmega.Mercury.Cli SkyOmega.Mercury.Cli.Sparql SkyOmega.Mercury.Cli.Turtle SkyOmega.Mercury.Mcp
          SkyOmega.Mercury.Daemon SkyOmega.DrHook.Mcp SkyOmega.DrHook.Viz.Tui SkyOmega.DrHook.Viz.Console"

# Where the work is done: in the code, or in a directory of its own for what is downloaded.
if [ -n "$version" ]; then
    WORK_DIR="$(mktemp -d)"
    trap 'rm -rf "$WORK_DIR"' EXIT
    NUPKG_DIR="$WORK_DIR"
else
    WORK_DIR="$(cd "$(dirname "$0")/.." && pwd -P)"
    NUPKG_DIR="$WORK_DIR/nupkg"
    if [ ! -f "$WORK_DIR/SkyOmega.sln" ]; then
        echo "This script is not in Sky Omega's code, so it has nothing to build. Say what to install, the newest release or a version:"
        echo "  bash $0 latest"
        echo "  bash $0 1.13.0"
        echo "The versions are on https://github.com/bemafred/sky-omega/releases."
        exit 1
    fi
fi

# The build, and `dotnet tool` itself, come with the .NET SDK: a runtime alone has neither. In the code global.json says
# which SDKs do, so dotnet is asked there.
sdk=$(cd "$WORK_DIR" && dotnet --version 2> /dev/null) || sdk=0
if [ "${sdk%%.*}" -lt 10 ]; then
    echo "Sky Omega's tools are built and installed with the .NET SDK, version 10 or later. It was not found:"
    if command -v dotnet > /dev/null; then
        sdks=$(dotnet --list-sdks)
        echo "$(command -v dotnet) has ${sdks:-no SDK, only a runtime}"
    else
        echo "there is no dotnet on the PATH."
    fi
    cat <<'EOF'
Get it from https://dotnet.microsoft.com/download. On Linux take Microsoft's own build, with dotnet-install.sh, and not
the distribution's package; how, and why, is in
https://github.com/bemafred/sky-omega/blob/main/docs/operations/runbook-linux-dotnet-runtime.md.
Nothing was cleaned, built or installed.
EOF
    exit 1
fi

# The install replaces the files of the tools it installs, and the clean before a build deletes this repository's build
# output (bin/). A process running from either keeps its old version until it restarts, and fails when it next loads a
# file that is gone. So the install refuses while one runs, and names each: by the files each process has open, read
# from /proc/<pid>/maps on Linux and from lsof on macOS.
if [ -d /proc/self ]; then
    running=$(for maps in /proc/[0-9]*/maps; do
        if awk -v store="$TOOLS_STORE" -v repo="$WORK_DIR/" '
            index($0, "/") { n = substr($0, index($0, "/"))
                             if (index(n, store) == 1 || (index(n, repo) == 1 && index(n, "/bin/"))) { found = 1; exit } }
            END { exit !found }' "$maps" 2>/dev/null; then
            pid=${maps#/proc/}; echo "${pid%/maps}"
        fi
    done)
else
    running=$(lsof -n -P -F pfn 2>/dev/null | awk -v store="$TOOLS_STORE" -v repo="$WORK_DIR/" '
        /^p/ { pid = substr($0, 2) }
        /^f/ { fd = substr($0, 2) }
        /^n/ && fd != "cwd" { n = substr($0, 2)
                              if (index(n, store) == 1 || (index(n, repo) == 1 && index(n, "/bin/"))) print pid }' | sort -u)
fi
if [ -n "$running" ]; then
    echo "Nothing was installed: Sky Omega tools are running, and the install would replace their files under them."
    echo "Stop these, then run the install again:"
    for pid in $running; do
        command=$(ps -ww -o command= -p "$pid") || continue   # it has ended since
        name=${command%% *}
        name=${name##*/}
        echo ""
        echo "  $name, process $pid"
        case "$name" in
            mercuryd)
                unit=$(ps -o unit= -p "$pid" 2> /dev/null) || unit=""   # systemd's name for it; macOS has none
                case "$unit" in
                    mercuryd*.service)
                        echo "    now:                sudo systemctl stop ${unit%.service}"
                        echo "    after the install:  sudo systemctl start ${unit%.service}" ;;
                    *)  echo "    End it where it was started, and start it again after the install." ;;
                esac ;;
            mercury-mcp | drhook-mcp)
                echo "    Disable its server in /mcp, in every Claude Code session that runs it, or in the other program that"
                echo "    does. Enable it again after the install." ;;
            drhook-worker)
                echo "    It ends with its drhook-mcp." ;;
            *)  echo "    End it: $command" ;;
        esac
    done
    exit 1
fi

if [ -n "$version" ]; then
    echo "Downloading Sky Omega's tools, version $version..."
    cd "$NUPKG_DIR"
    for file in SHA256SUMS $(printf "%s.$version.nupkg " $packages); do
        if ! curl -sSfL --retry 3 -O "$from/$file"; then
            echo "$from/$file could not be downloaded."
            echo "The versions are on https://github.com/bemafred/sky-omega/releases. Nothing was installed."
            exit 1
        fi
    done
    # Each package's line has to be in SHA256SUMS, whole. macOS has always had shasum, a small Linux only sha256sum.
    for file in *.nupkg; do
        if ! grep -Fxq "$(shasum -a 256 "$file" 2> /dev/null || sha256sum "$file")" SHA256SUMS; then
            echo "$file is not the file that SHA256SUMS names. Nothing was installed."
            exit 1
        fi
    done
else
    echo "Building and packing Sky Omega tools..."
    # Clean both configurations: out-of-solution ProjectReferences (the legacy VSTest
    # integration target) can leave stale Debug obj/ state that breaks subsequent
    # Release builds with CS0006 "ref/*.dll could not be found".
    dotnet clean "$WORK_DIR/SkyOmega.sln" -c Release -v quiet
    dotnet clean "$WORK_DIR/SkyOmega.sln" -c Debug   -v quiet
    # -m:1 serializes project builds — avoids the ref-assembly race on cold builds.
    dotnet build "$WORK_DIR/SkyOmega.sln" -c Release -m:1
    dotnet pack "$WORK_DIR/SkyOmega.sln" -c Release --no-build -o "$NUPKG_DIR"
    version=$(dotnet msbuild "$WORK_DIR/Directory.Build.props" -getProperty:Version)
fi

echo ""
echo "Installing tools..."

# This version exactly, from this directory alone (ADR-012). With nuget.org among the sources, a package there under
# one of these names with a higher version would be installed. An update also installs a tool that is not there yet.
for pkg in $packages; do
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
