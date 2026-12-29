# Operational runbook: mercuryd behind IIS on Windows

**Status:** Draft — 2026-12-29 ([ADR-069](../adrs/mercury/ADR-069-mercurys-own-page-and-a-store-behind-a-web-server.md) D7,
[ADR-070](../adrs/mercury/ADR-070-mercurys-own-http-server.md) Step 4), run on our own test machine from a build.
[What is measured](#what-is-measured) says what stands on a run and what does not yet.
**Audience:** Whoever puts a Mercury store behind a site in IIS

## TL;DR

IIS has the site: its name, its certificate and HTTPS, and the login, if there is one. Microsoft's module for
ASP.NET Core, which is in IIS, starts `mercuryd`, passes each request on to it, and stops it in order. mercuryd has
the store, and answers only what IIS passes on.

| What | Where |
|---|---|
| IIS's module | `AspNetCoreModuleV2`, from Microsoft's .NET Hosting Bundle |
| Microsoft's .NET, 10 or later | `C:\Program Files\dotnet` |
| `mercuryd`, and `mercury` to look into the store | `C:\sky-omega` |
| The store, `demo` | `C:\mercury\stores\demo` |
| The site's directory: one file, `web.config` | `C:\mercury\site` |
| What mercuryd says at its start and stop | `C:\mercury\logs` |

mercuryd is told that it is under IIS with `--iis`, from Sky Omega 1.14.0.

## Install

**1. IIS,** the Windows feature, and then **Microsoft's .NET Hosting Bundle**, which holds the module and the .NET
runtime. Microsoft says to install IIS first, or to repair the bundle after it. mercuryd needs the .NET runtime and
the module; it does not use the ASP.NET Core runtime the bundle also installs.

**2. The tools,** from the [releases page](https://github.com/bemafred/sky-omega/releases), in an empty directory,
with the .NET SDK. Put the release's version in the first line:

```powershell
$version = '<version>'
$release = "https://github.com/bemafred/sky-omega/releases/download/v$version"
foreach ($file in 'SHA256SUMS', "SkyOmega.Mercury.Daemon.$version.nupkg", "SkyOmega.Mercury.Cli.$version.nupkg") { Invoke-WebRequest "$release/$file" -OutFile $file }
Get-FileHash *.nupkg -Algorithm SHA256 | ForEach-Object { if (-not (Select-String -Path SHA256SUMS -Pattern $_.Hash -Quiet)) { throw "$($_.Path) is not the release's" } }
dotnet tool install SkyOmega.Mercury.Daemon --tool-path C:\sky-omega --version $version --source $PWD
dotnet tool install SkyOmega.Mercury.Cli --tool-path C:\sky-omega --version $version --source $PWD
```

**3. The pool and the site,** as an administrator. The site's name and its binding are yours; here it is
`demo.example.org` on port 80, and HTTPS is added in IIS as for any site.

```powershell
$appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
New-Item -ItemType Directory -Force C:\mercury\site, C:\mercury\stores\demo, C:\mercury\logs
& $appcmd add apppool /name:mercury /managedRuntimeVersion:
& $appcmd set apppool mercury /processModel.idleTimeout:00:00:00 /recycling.disallowOverlappingRotation:true /recycling.periodicRestart.time:00:00:00
& $appcmd add site /name:mercury /bindings:http/*:80:demo.example.org /physicalPath:C:\mercury\site
& $appcmd set app "mercury/" /applicationPool:mercury
& $appcmd unlock config "mercury" -section:system.webServer/handlers /commit:apphost
icacls C:\mercury\stores\demo /grant "IIS AppPool\mercury:(OI)(CI)M"
icacls C:\mercury\logs /grant "IIS AppPool\mercury:(OI)(CI)M"
icacls C:\sky-omega /grant "IIS AppPool\mercury:(OI)(CI)RX"
```

**4. `C:\mercury\site\web.config`:**

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <system.webServer>
    <handlers>
      <add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" />
    </handlers>
    <aspNetCore processPath="C:\sky-omega\mercuryd.exe"
                arguments="-d C:\mercury\stores\demo --profile Graph --iis --name demo.example.org"
                hostingModel="OutOfProcess" shutdownTimeLimit="60" forwardWindowsAuthToken="false"
                stdoutLogEnabled="true" stdoutLogFile="C:\mercury\logs\mercuryd" />
  </system.webServer>
</configuration>
```

## The settings

| Setting | Why |
|---|---|
| `--iis` | mercuryd listens on `127.0.0.1`, at the port the module gives it in `ASPNETCORE_PORT`, and answers only a request that carries the module's token, which it was given in `ASPNETCORE_TOKEN`. Anything else that reaches the port, from the machine itself, is answered 403: it came past IIS, and past IIS's login. `--listen` and `--port` are refused beside it. |
| `--name demo.example.org` | IIS passes a request's `Host` on as its client wrote it, and mercuryd answers only the names it has (ADR-070 D6). Give each name the site is bound to. It answers to `127.0.0.1`, `localhost` and `[::1]` too, since it listens on loopback: a request sent to IIS on the machine itself under one of them. |
| `-d <path>` | The store's directory. The pool's user has no stores' directory of its own worth using, so the store is given by its path. |
| `--read-only` | Add it when nobody is to update the store over HTTP. Without it, whoever IIS lets through may. |
| no `--certificate` | The site in IIS has the certificate. What IIS passes on to mercuryd stays on this machine, in plain HTTP, and mercuryd refuses a certificate of its own beside `--iis`. |
| `hostingModel="OutOfProcess"` | mercuryd is a process of its own. The module's other model loads an ASP.NET Core application into IIS's worker. |
| `shutdownTimeLimit="60"` | How long the module waits for mercuryd to end before it kills it: 10 seconds when not given, 600 at most. mercuryd lets the requests in progress finish and then closes the store, so give it the longest query you allow and some more. An idle mercuryd with a small store ended at once. |
| `forwardWindowsAuthToken="false"` | With Windows login on, the module otherwise gives mercuryd a handle to the user's login with each request. mercuryd does not read who the user is, so the setting saves the module the work. mercuryd closes a handle it is given all the same, so a site without the setting loses nothing. |
| The pool: no managed runtime | The worker loads no .NET Framework. |
| The pool: `idleTimeout` 0 | IIS otherwise stops the worker, and mercuryd with it, after 20 minutes without a request, and the next request waits for the store to be opened. |
| The pool: `disallowOverlappingRotation` | At a recycle IIS otherwise starts the new worker while the old one still runs. A store has one process: the second mercuryd would be refused. |
| The pool: `periodicRestart` 0 | IIS otherwise recycles the pool every 29 hours. |
| The `handlers` section unlocked | A site may not name a handler of its own until it is. |

IIS's own limits come before mercuryd's: a query string over 2 048 characters is answered 404 and a body over 30 MB
413. The site's `requestLimits` raises them; until then a long query in a GET never reaches Mercury.

**Login.** IIS has it: turn Windows login on and anonymous access off for the site, and IIS refuses whoever is not
logged in, and its own rules say which group may reach `/sparql/update`. mercuryd does not know who the user is.

**A pool on Windows arm64** runs its worker as x64 under emulation unless told otherwise, and the module works there.
A native arm64 worker (`enableEmulationOnWinArm64` false) works too, when every module registered in IIS has an arm64
build: IIS loads them all into each worker.

## Check that it serves

```powershell
curl.exe -s -m 30 "http://demo.example.org/sparql?query=ASK%7B%7D"
Get-Content C:\mercury\logs\mercuryd_*.log -Tail 12
Get-Content C:\mercury\stores\demo\mercury.log -Tail 5
```

The first request starts mercuryd, so it waits for the store to be opened. The log in `C:\mercury\logs` holds what
mercuryd says at its start: its version, the .NET it runs on, the store, `HTTP: http://127.0.0.1:<port>/sparql`,
`IIS: on the port IIS gave; only what IIS passes on is answered`, and `Ready.` A request sent to that port by hand
is answered 403.

When the site answers 502.5 or 500.30, the module could not start mercuryd: the same log says why, and so does the
Application event log, under `IIS AspNetCore Module V2`.

## Stop, upgrade, remove

```powershell
& $appcmd stop apppool mercury
& $appcmd start apppool mercury
```

A stop of the pool, a recycle, a file `app_offline.htm` in the site's directory, and `iisreset` all stop mercuryd the
same way: the module asks it to stop, and kills it only when `shutdownTimeLimit` has passed. mercuryd says
`mercuryd stopped.` in its log, and the store's `mercury.log` has `mercuryd stops`.

An upgrade stops the pool first, since it replaces mercuryd's files. Download the new version as in step 2, then:

```powershell
& $appcmd stop apppool mercury
dotnet tool update SkyOmega.Mercury.Daemon --tool-path C:\sky-omega --version $version --source $PWD
dotnet tool update SkyOmega.Mercury.Cli --tool-path C:\sky-omega --version $version --source $PWD
& $appcmd start apppool mercury
```

Stop the pool before `mercury` opens the store to load, rebuild or convert: a store has one process.

To remove it: `appcmd delete site mercury`, `appcmd delete apppool mercury`, `dotnet tool uninstall` for each tool
with `--tool-path C:\sky-omega`, and the directories.

## What is measured

On Windows 11 arm64, IIS 10 and the module's version 20.0.26324.16, 2026-12-29, with mercuryd on Mercury's own HTTP
server ([ADR-071](../adrs/mercury/ADR-071-mercuryds-endpoint-on-kestrel.md), "Behind IIS's module for ASP.NET
Core"):

- The module gives the port in `ASPNETCORE_PORT` and its token in `ASPNETCORE_TOKEN`, connects to `127.0.0.1`, and
  passes on the client's `Host` and adds `MS-ASPNETCORE-TOKEN` to each request. It does not put the port into the
  arguments: `%ASPNETCORE_PORT%` there arrives as written.
- At each of the four stops mercuryd ended in order, and the data was kept. A program that ignores the request to
  stop is killed after `shutdownTimeLimit`.
- The pool's settings above, the unlocked section and the rights are those of that trial; a native arm64 pool ran
  too.

With `--iis`, the same day, on a native arm64 pool, from a build of the code:

- Through IIS the query, the page and `/status` were answered. Sent to mercuryd's port by hand, a request without
  the token, one with another token, and the page were each answered 403.
- A start with `--iis` and nothing from IIS, and one with `--port` beside it, each said why and exited 1.
- With Windows login on and anonymous access off, IIS answered 401 to a request without a login, and mercuryd saw
  none of it.
- `forwardWindowsAuthToken`: with the default, the handles of a mercuryd that did not yet close what it was given
  went from 366 to 566 to 766 over twice 200 requests with a login; with `false` they stayed at 337, as they did
  without a login.
- A stop of the pool, with `shutdownTimeLimit` not given, ended mercuryd in order.

With mercuryd closing the login handle, the same day and pool:

- With Windows login on and `forwardWindowsAuthToken` at its default, mercuryd's handles stayed at 336 over twice
  200 requests with a login, and no request failed. A count asked with a login was answered.
- The module passes on none of a client's own `MS-ASPNETCORE` headers. A client sent three of them: the program
  behind IIS got the module's token and, with a login, the module's handle, and none of the client's. So the handle
  mercuryd closes is one the module made.
- mercuryd's test of the closing ran on Windows: it passed on the code, and failed on a mercuryd that does not close
  the handle (200 more handles after 200 requests) and on one that closes it of a request without the token.

Measured on Linux too, in mercuryd's tests, where the test is the module.

**Not yet measured:** HTTPS on the site; a site bound to a name of its own; the install with `--tool-path` and the
directories as written here, which the trial ran from a build in a directory of its own; a stop while a long query
runs.
