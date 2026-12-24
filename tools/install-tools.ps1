# Install Sky Omega tools as .NET global tools from local source.
# Usage: .\tools\install-tools.ps1

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$NupkgDir = Join-Path $ScriptDir "nupkg"
$ToolsDir = Join-Path $env:USERPROFILE ".dotnet\tools"
$Commands = [ordered]@{
    "mercury"            = "SPARQL CLI with persistent store"
    "mercury-sparql"     = "SPARQL query engine demo"
    "mercury-turtle"     = "Turtle parser demo"
    "mercury-mcp"        = "MCP server for Claude"
    "mercuryd"           = "One store served until it is stopped, as a service"
    "drhook-mcp"         = "MCP server for .NET runtime inspection"
    "drhook-viz-tui"     = "Full-screen dashboard of the live debug session"
    "drhook-viz-console" = "Tail of the live debug session as text"
}

# The build, and `dotnet tool` itself, come with the .NET SDK: a runtime alone has neither. global.json says which SDKs
# do, so dotnet is asked there. Through cmd, because Windows PowerShell stops at what a program writes to standard error.
cmd /c "cd /d ""$ScriptDir"" && dotnet --version >nul 2>nul"
if ($LASTEXITCODE -ne 0) {
    Write-Host "Sky Omega's tools are built and installed with the .NET SDK, version 10 or later. It was not found:"
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($dotnet) {
        $sdks = (dotnet --list-sdks) -join "`n"
        Write-Host "$($dotnet.Source) has $(if ($sdks) { $sdks } else { 'no SDK, only a runtime' })"
    } else {
        Write-Host "there is no dotnet on the PATH."
    }
    Write-Host @"
Get it from https://dotnet.microsoft.com/download.
Nothing was cleaned, built or installed.
"@
    exit 1
}

# The install replaces the files of the tools it installs, and the clean below deletes this repository's build output
# (bin\). A process running from either keeps its old version until it restarts, and fails when it next loads a file
# that is gone. So the install refuses while one runs, and names each: a tool's command in the global tools directory,
# a program in this repository's bin\, or a command line that runs a file of an installed tool (drhook-worker).
$running = @(Get-CimInstance Win32_Process | Where-Object {
    $path = $_.ExecutablePath
    ($path -and $Commands.Contains([IO.Path]::GetFileNameWithoutExtension($path)) -and
        [IO.Path]::GetDirectoryName($path) -eq $ToolsDir) -or
    ($path -and $path.StartsWith("$ScriptDir\", [StringComparison]::OrdinalIgnoreCase) -and $path.Contains("\bin\")) -or
    ($_.CommandLine -and $_.CommandLine.IndexOf("$ToolsDir\.store\skyomega.", [StringComparison]::OrdinalIgnoreCase) -ge 0)
})
if ($running.Count -gt 0) {
    Write-Host "Sky Omega tools are running. The install would replace their files, or its clean delete them, under them:"
    foreach ($process in $running) { Write-Host "  $($process.ProcessId)  $($process.CommandLine)" }
    Write-Host @"
A running tool keeps its old version until it restarts, and fails when it next loads a file that is gone.
Stop each one, then run the install again:
  mercury-mcp, drhook-mcp and its drhook-worker: disable the server in Claude Code's /mcp, in every session that
    runs it, and enable it after the install.
  mercuryd: stop it (as a service, Stop-Service mercuryd), and start it after the install.
  mercury, mercury-sparql, mercury-turtle, drhook-viz-tui, drhook-viz-console, a test run: end it.
Nothing was cleaned, built or installed.
"@
    exit 1
}

Write-Host "Building and packing Sky Omega tools..."
# Clean both configurations: out-of-solution ProjectReferences (the legacy VSTest
# integration target) can leave stale Debug obj/ state that breaks subsequent
# Release builds with CS0006 "ref/*.dll could not be found".
dotnet clean (Join-Path $ScriptDir "SkyOmega.sln") -c Release -v quiet
dotnet clean (Join-Path $ScriptDir "SkyOmega.sln") -c Debug   -v quiet
# -m:1 serializes project builds — avoids the ref-assembly race on cold builds.
dotnet build (Join-Path $ScriptDir "SkyOmega.sln") -c Release -m:1
dotnet pack (Join-Path $ScriptDir "SkyOmega.sln") -c Release --no-build -o $NupkgDir

Write-Host ""
Write-Host "Installing tools..."

$packages = @(
    "SkyOmega.Mercury.Cli",
    "SkyOmega.Mercury.Cli.Sparql",
    "SkyOmega.Mercury.Cli.Turtle",
    "SkyOmega.Mercury.Mcp",
    "SkyOmega.Mercury.Daemon",
    "SkyOmega.DrHook.Mcp",
    "SkyOmega.DrHook.Viz.Tui",
    "SkyOmega.DrHook.Viz.Console"
)

# The version just packed, from this directory alone (ADR-012). With nuget.org among the sources, a package there under
# one of these names with a higher version would be installed. An update also installs a tool that is not there yet.
$version = dotnet msbuild (Join-Path $ScriptDir "Directory.Build.props") -getProperty:Version

foreach ($pkg in $packages) {
    Write-Host "  $pkg"
    dotnet tool update -g $pkg --version $version --source $NupkgDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Write-Host ""
Write-Host "Done. Available commands:"
foreach ($command in $Commands.Keys) { Write-Host ("  {0,-15} - {1}" -f $command, $Commands[$command]) }
