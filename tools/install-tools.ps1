# Install Sky Omega tools as .NET global tools.
# Usage: .\tools\install-tools.ps1            builds the code this script is in, and installs that
#        .\install-tools.ps1 1.13.0           installs that version from GitHub, a release or a prerelease (ADR-012);
#                                             it needs no code, so a copy of this script alone will do
#        .\install-tools.ps1 latest           installs the newest release; a prerelease is installed by its version
# A second argument is a URL to take the version's files from, instead of GitHub: the release workflow tries them so,
# before it publishes them.
param(
    [string] $Version,
    [string] $From
)

$ErrorActionPreference = "Stop"

if ($Version -eq "latest") {
    # GitHub answers with the address of the newest release, which ends with its tag; a prerelease is never that one.
    $newest = curl.exe -sSfL --retry 3 -o NUL -w "%{url_effective}" https://github.com/bemafred/sky-omega/releases/latest
    if ($LASTEXITCODE -ne 0 -or $newest -notmatch "/releases/tag/v([^/]+)$") {
        Write-Host "GitHub names no latest release. The versions, prereleases too, are on"
        Write-Host "https://github.com/bemafred/sky-omega/releases; give one of them instead. Nothing was installed."
        exit 1
    }
    $Version = $Matches[1]
}
if (-not $From) { $From = "https://github.com/bemafred/sky-omega/releases/download/v$Version" }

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

# Where the work is done: in the code, or in a directory of its own for what is downloaded.
if ($Version) {
    $download = Join-Path ([IO.Path]::GetTempPath()) "sky-omega-$([Guid]::NewGuid())"
    New-Item -ItemType Directory $download | Out-Null
    $WorkDir = $NupkgDir = $download
} else {
    $download = $null
    $WorkDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
    $NupkgDir = Join-Path $WorkDir "nupkg"
    if (-not (Test-Path (Join-Path $WorkDir "SkyOmega.sln"))) {
        Write-Host "This script is not in Sky Omega's code, so it has nothing to build. Say what to install, the newest release or a version:"
        Write-Host "  $($MyInvocation.MyCommand.Path) latest"
        Write-Host "  $($MyInvocation.MyCommand.Path) 1.13.0"
        Write-Host "The versions are on https://github.com/bemafred/sky-omega/releases."
        exit 1
    }
}

try {   # what is downloaded is removed at the end, however it ends

# The build, and `dotnet tool` itself, come with the .NET SDK: a runtime alone has neither. In the code global.json says
# which SDKs do, so dotnet is asked there. Through cmd, because Windows PowerShell stops at what a program writes to
# standard error.
$sdk = cmd /c "cd /d ""$WorkDir"" && dotnet --version 2>nul"
if ($LASTEXITCODE -ne 0 -or [int]("$sdk" -split "\.")[0] -lt 10) {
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

# The install replaces the files of the tools it installs, and the clean before a build deletes this repository's build
# output (bin\). A process running from either keeps its old version until it restarts, and fails when it next loads a
# file that is gone. So the install refuses while one runs, and names each: a tool's command in the global tools
# directory, a program in this repository's bin\, or a command line that runs a file of an installed tool
# (drhook-worker).
$running = @(Get-CimInstance Win32_Process | Where-Object {
    $path = $_.ExecutablePath
    ($path -and $Commands.Contains([IO.Path]::GetFileNameWithoutExtension($path)) -and
        [IO.Path]::GetDirectoryName($path) -eq $ToolsDir) -or
    ($path -and $path.StartsWith("$WorkDir\", [StringComparison]::OrdinalIgnoreCase) -and $path.Contains("\bin\")) -or
    ($_.CommandLine -and $_.CommandLine.IndexOf("$ToolsDir\.store\skyomega.", [StringComparison]::OrdinalIgnoreCase) -ge 0)
})
if ($running.Count -gt 0) {
    Write-Host "Nothing was installed: Sky Omega tools are running, and the install would replace their files under them."
    Write-Host "Stop these, then run the install again:"
    foreach ($process in $running) {
        $name = [IO.Path]::GetFileNameWithoutExtension($process.Name)
        Write-Host ""
        Write-Host "  $name, process $($process.ProcessId)"
        switch ($name) {
            "mercuryd" {
                $service = Get-CimInstance Win32_Service -Filter "ProcessId = $($process.ProcessId)"
                if ($service) {
                    Write-Host "    now:                Stop-Service $($service.Name)"
                    Write-Host "    after the install:  Start-Service $($service.Name)"
                } else {
                    Write-Host "    End it where it was started, and start it again after the install."
                }
            }
            { $_ -in "mercury-mcp", "drhook-mcp" } {
                Write-Host "    Disable its server in /mcp, in every Claude Code session that runs it, or in the other program that"
                Write-Host "    does. Enable it again after the install."
            }
            "drhook-worker" { Write-Host "    It ends with its drhook-mcp." }
            default { Write-Host "    End it: $($process.CommandLine)" }
        }
    }
    exit 1
}

if ($Version) {
    Write-Host "Downloading Sky Omega's tools, version $Version..."
    $files = $packages | ForEach-Object { "$_.$Version.nupkg" }
    foreach ($file in @("SHA256SUMS") + $files) {
        curl.exe -sSfL --retry 3 -o (Join-Path $NupkgDir $file) "$From/$file"
        if ($LASTEXITCODE -ne 0) {
            Write-Host "$From/$file could not be downloaded."
            Write-Host "The versions are on https://github.com/bemafred/sky-omega/releases. Nothing was installed."
            exit 1
        }
    }
    # Each package's line has to be in SHA256SUMS, whole.
    $sums = Get-Content (Join-Path $NupkgDir "SHA256SUMS")
    foreach ($file in $files) {
        if ($sums -notcontains "$((Get-FileHash (Join-Path $NupkgDir $file) -Algorithm SHA256).Hash)  $file") {
            Write-Host "$file is not the file that SHA256SUMS names. Nothing was installed."
            exit 1
        }
    }
} else {
    Write-Host "Building and packing Sky Omega tools..."
    # Clean both configurations: out-of-solution ProjectReferences (the legacy VSTest
    # integration target) can leave stale Debug obj/ state that breaks subsequent
    # Release builds with CS0006 "ref/*.dll could not be found".
    dotnet clean (Join-Path $WorkDir "SkyOmega.sln") -c Release -v quiet
    dotnet clean (Join-Path $WorkDir "SkyOmega.sln") -c Debug   -v quiet
    # -m:1 serializes project builds — avoids the ref-assembly race on cold builds.
    dotnet build (Join-Path $WorkDir "SkyOmega.sln") -c Release -m:1
    dotnet pack (Join-Path $WorkDir "SkyOmega.sln") -c Release --no-build -o $NupkgDir
    $Version = dotnet msbuild (Join-Path $WorkDir "Directory.Build.props") -getProperty:Version
}

Write-Host ""
Write-Host "Installing tools..."

# This version exactly, from this directory alone (ADR-012). With nuget.org among the sources, a package there under
# one of these names with a higher version would be installed. An update also installs a tool that is not there yet.
foreach ($pkg in $packages) {
    Write-Host "  $pkg"
    dotnet tool update -g $pkg --version $Version --source $NupkgDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Write-Host ""
Write-Host "Done. Available commands:"
foreach ($command in $Commands.Keys) { Write-Host ("  {0,-15} - {1}" -f $command, $Commands[$command]) }

} finally {
    if ($download) { Remove-Item -Recurse -Force $download }
}
