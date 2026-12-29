# Operational runbook: mercuryd as a systemd service on Linux

**Status:** In force since 2026-11-28 ([ADR-065](../adrs/mercury/ADR-065-mercuryd.md) Step 7)
**Audience:** Whoever installs, upgrades or stops mercuryd on a Linux machine

## TL;DR

mercuryd serves one store, over HTTP and its attach socket, until it is stopped (ADR-065). On Linux it is a systemd
system unit, so it starts at boot with nobody logged in, and systemd starts it again when it fails. The unit is
[`src/Mercury.Daemon/Service/mercuryd.service`](../../src/Mercury.Daemon/Service/mercuryd.service). It runs as a user of
its own, and nothing of it is in anybody's home directory:

| What | Where |
|---|---|
| Microsoft's .NET | `/opt/dotnet` |
| `mercuryd`, and `mercury` to look into the store | `/opt/sky-omega` |
| The store, `shared` | `/var/lib/mercuryd/shared` |
| The user | `mercury`, whom nobody can log in as |

It is reached from its own machine alone, on port 3032. On your own machine you may rather
[run it as yourself](#as-yourself-on-your-own-machine), with the tools and stores you already have.

## Install

**1. .NET**, Microsoft's and not the distribution's ([why](runbook-linux-dotnet-runtime.md)). Installing the tools takes
the SDK, version 10 or later:

```bash
curl -sSfLO https://dot.net/v1/dotnet-install.sh
sudo bash dotnet-install.sh --channel 10.0 --install-dir /opt/dotnet
```

**2. The tools**, from the [releases page](https://github.com/bemafred/sky-omega/releases), in an empty directory. Put
the release's version in the first line:

```bash
version=<version>
release=https://github.com/bemafred/sky-omega/releases/download/v$version
curl -sSfL --remote-name-all $release/SHA256SUMS $release/SkyOmega.Mercury.{Daemon,Cli}.$version.nupkg
sha256sum --check --ignore-missing SHA256SUMS
sudo /opt/dotnet/dotnet tool install SkyOmega.Mercury.Daemon --tool-path /opt/sky-omega --version $version --source "$PWD"
sudo /opt/dotnet/dotnet tool install SkyOmega.Mercury.Cli --tool-path /opt/sky-omega --version $version --source "$PWD"
```

**3. The user and the unit.** The unit is in the code, or by itself at
`https://raw.githubusercontent.com/bemafred/sky-omega/v<version>/src/Mercury.Daemon/Service/mercuryd.service`; up to
`v1.13.0-preview.2` that is our own machine's, so take a later one.

```bash
sudo useradd --system --user-group --no-create-home --shell /usr/sbin/nologin mercury
sudo cp mercuryd.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now mercuryd
```

## The unit

| Line | Why |
|---|---|
| `User=mercury` | The store and its attach socket are that user's. |
| `StateDirectory=mercuryd`, `StateDirectoryMode=0700` | systemd makes `/var/lib/mercuryd` for the user before the start. Only that user and root can read the store, or attach to it. |
| `Environment=DOTNET_ROOT=…` | The tools' launcher finds the runtime by it: a service gets no login shell's environment. |
| `ExecStart=… -d /var/lib/mercuryd/shared --profile Graph` | The store by its path. `--store <name>` would look in the user's home directory, and this user has none. The profile applies only when the store is made; a store that exists keeps its own. With no `--listen` it listens on `localhost` (D4). |
| `Type=notify` | systemd counts it started once the store is open and both endpoints listen: `systemctl start` waits for that, and fails, with the reason in the journal, when the start fails. `systemctl status` shows its status: its version and the .NET it runs on (Q6). From 1.10.2: an earlier mercuryd tells systemd nothing, and would stay `activating`. |
| `TimeoutStartSec=infinity` | The start lasts as long as the store's open, which replays the store's log after a crash. With a limit, a start that took longer would be killed and started again, and never serve. While the store opens, `systemctl status` says `activating (start)`. |
| `Restart=on-failure`, `RestartSec=5` | A start that fails exits 1 (D3), and is started again. |
| `TimeoutStopSec=120` | A stop lets the queries in progress finish, and a query's SERVICE call may wait up to 105 seconds. After 120, SIGKILL; the store's next open replays its log (ADR-058). |

A store has one process: while one holds it, a second that opens it is refused (`A store is served by one process.`),
mercuryd's start too.

## Your machine's own settings

They go in a file beside the unit, which systemd reads after it, so that a new unit does not overwrite them.
`sudo systemctl edit mercuryd` opens that file. An empty `ExecStart=` takes the unit's away, and the next one replaces
it. Then `sudo systemctl restart mercuryd`.

### Let other machines reach it

```ini
[Service]
ExecStart=
ExecStart=/opt/sky-omega/mercuryd -d /var/lib/mercuryd/shared --profile Graph --listen <address>
```

- **There is no authentication.** Whoever reaches the address may query the store and update it. Listen only on a network
  where everybody may: a private one, such as a VPN's. `--read-only` takes no updates over HTTP.
- **`--listen` is an address or a name of this machine**, given once for each. A request is answered only when it uses
  one of them, so give both to use both. With `--listen`, `localhost` is no longer listened on unless it is given too.
- **`--name <host>` is a name mercuryd answers to beside those:** the name of what stands in front of it, a web server
  or an ingress that passes requests on to it under its own name. A request under any other name is refused with 400.
- **When the address comes from a service**, such as a VPN's, add an `[Unit]` section with `After=<its unit>`.
  mercuryd then starts after it, and stops before it. Without it a start before the address is up fails, and systemd
  starts it again 5 seconds later.
- **A firewall** that is on (`sudo ufw status`) must let that network reach the port, 3032.

### HTTPS, with a certificate

From Sky Omega 1.14.0 mercuryd serves HTTPS itself when it is given a certificate and its key
([ADR-070](../adrs/mercury/ADR-070-mercurys-own-http-server.md) D9). `mercury` and `mercury-mcp` take the same two
options, on `localhost`.

```ini
[Service]
ExecStart=
ExecStart=/opt/sky-omega/mercuryd -d /var/lib/mercuryd/shared --profile Graph --listen <name> --certificate /etc/mercuryd/certificate.pem --certificate-key /etc/mercuryd/key.pem
```

- **Where the certificate comes from is yours:** your organisation's authority, a public one, or one you make. Mercury
  fetches none and renews none.
- **Two PEM files.** The certificate's file holds the certificate first and, after it, the authority's intermediate
  certificates: a client needs them to follow the certificate to a root it trusts. The key's file holds the
  certificate's key, RSA or elliptic-curve (ECDSA), under no passphrase. The user `mercury` must be able to read both,
  and nobody else the key.
- **HTTPS alone, on the same port.** With a certificate there is no HTTP beside it: a client uses
  `https://<name>:3032/sparql`, and a request in plain HTTP gets no answer.
- **The name a client uses** must be one of the certificate's names, or the client refuses the certificate, and one
  that mercuryd answers to (`--listen`, `--name`), or mercuryd refuses the request. The start says both, and mercuryd
  does not compare them:

  ```
    HTTP: https://store.example.org:3032/sparql
    Certificate: store.example.org, until 2027-03-01
  ```
- **A renewed certificate takes effect at a restart:** `sudo systemctl restart mercuryd`, once what renews it has
  written the files. A certificate past its last day is served all the same, since a refused start would take the
  attach socket down with it; the start and the store's log then say `The certificate's last day was <day>: clients
  refuse it.`
- **Files that cannot serve HTTPS fail the start:** mercuryd says which file and why, exits 1, and has opened no
  store.
- **HTTPS is not a login.** It keeps what is sent from being read or changed on the way, and shows a client that the
  server is the one its certificate names. Whoever reaches the address may still query the store and update it.
- **The encryption is the system's,** OpenSSL on Linux, through .NET. Mercury chooses no cipher, and speaks
  HTTP/1.1 only.
- **TLS 1.2 and TLS 1.3 are served, and no older version.** TLS 1.0 and 1.1 are withdrawn (RFC 8996), and mercuryd
  refuses them whatever the system's OpenSSL configuration allows (ADR-070 D9 and Q8).

### As yourself, on your own machine

With the tools that [`install-tools`](../tutorials/installation-and-tools.md#installing-a-release) put in your home
directory, and the store by its name, where `mercury --store shared` finds it too. Of the install above only the unit is
needed, without `enable --now` until this file is in place:

```ini
[Service]
User=<you>
StateDirectory=
Environment=DOTNET_ROOT=/home/<you>/.dotnet
ExecStart=
ExecStart=/home/<you>/.dotnet/tools/mercuryd --store shared --profile Graph
```

### A second mercuryd

Install the unit under another name (`mercuryd-<store>.service`), and give it its own store and `--port`.

## Check that it serves

On the machine:

```bash
systemctl status mercuryd
journalctl -u mercuryd -b                     # its standard error: the store, the endpoint, "Ready."
sudo tail /var/lib/mercuryd/shared/mercury.log
```

`systemctl status` says `Active: active (running)` once it serves, and shows its status, from 1.10.2:

```
Status: "mercuryd 1.13.0+<commit> on .NET 10.0.16 at /opt/dotnet/shared/Microsoft.NETCore.App/10.0.16"
```

The version with the commit it was built from, and the .NET it runs on, from where. That .NET should be Microsoft's,
under `/opt/dotnet`, not the distribution's under `/usr/lib/dotnet`, and the newest patch installed there.
A patch of .NET is most often a security fix, and mercuryd runs on it only from its next start: after a .NET patch
is installed, `sudo systemctl restart mercuryd`, and the status names it. The journal keeps the `Runtime:` line of
each start.

Ask it, on the machine, or from another at an address it listens on:

```bash
curl -s http://localhost:3032/sparql \
  --data-urlencode 'query=SELECT (COUNT(*) AS ?n) WHERE { ?s ?p ?o }' -H 'Accept: text/tab-separated-values'
curl -s http://localhost:3032/sparql/update \
  -H 'Content-Type: application/sparql-update' --data 'INSERT DATA { <urn:s> <urn:p> "a test" }'
sudo DOTNET_ROOT=/opt/dotnet /opt/sky-omega/mercury --attach -d /var/lib/mercuryd/shared   # the REPL
```

## Stop, upgrade, remove

```bash
sudo systemctl stop mercuryd                  # SIGTERM: the store is closed, and the stop is in mercury.log
sudo systemctl disable --now mercuryd && sudo rm /etc/systemd/system/mercuryd.service && sudo systemctl daemon-reload
```

An upgrade stops it first, since it replaces its files. Download the new version as in step 2 of the install, then:

```bash
sudo systemctl stop mercuryd
sudo /opt/dotnet/dotnet tool update SkyOmega.Mercury.Daemon --tool-path /opt/sky-omega --version $version --source "$PWD"
sudo /opt/dotnet/dotnet tool update SkyOmega.Mercury.Cli --tool-path /opt/sky-omega --version $version --source "$PWD"
sudo systemctl start mercuryd
```

Where it runs as yourself, `install-tools.sh <version>` between the stop and the start does it. It refuses while a Sky
Omega tool of yours runs, mercuryd too, and names each one with how to stop it.

The upgrade from a release before 1.10.2 needs the new unit too, copied after the install: an earlier mercuryd tells
systemd nothing, and under this unit its start would stay `activating`.

From 1.10.0 the attach socket is `<store>/mercury.sock`, the same for mercury-mcp and mercuryd (ADR-068 D3); before
it, mercuryd's was `mercuryd.sock`. `mercury --attach` looks for the socket of its own version: upgrade it
with mercuryd.

Stop it before `mercury` opens the store to load, rebuild or convert: a store has one process.

## elite, our own

elite serves `shared` over our Tailscale network, as Martin's user. Its unit was installed before 2026-12-26, whole,
with these values in it; it works as it is. Should the unit be installed there anew, they go in the file that `systemctl edit` opens first,
or mercuryd serves another, empty store on `localhost`:

```ini
[Unit]
After=snap.tailscale.tailscaled.service

[Service]
User=bemafred
StateDirectory=
Environment=DOTNET_ROOT=/home/bemafred/.dotnet
ExecStart=
ExecStart=/home/bemafred/.dotnet/tools/mercuryd --store shared --profile Graph --listen 100.67.254.98 --listen elite.tail7f8646.ts.net
```

Tailscale is a snap there, so its unit has that name. The unit installed there says `tailscaled.service`, which does not
exist on elite, so at a shutdown the network went down before mercuryd had stopped. mercuryd then never ended, and systemd
killed it after 120 seconds, at each of three restarts; from 1.13.0 it stops all the same.

## What it looks like

Measured on zbook, 2026-12-26, with this unit and the install above, `1.13.0-preview.2` on .NET 10.0.16, installed by
Martin:

- **The start** made `/var/lib/mercuryd` with mode 0700 for the user `mercury`, and the store in it. No home directory
  was made. Another user could not list the store's directory, and could query and update the store over HTTP.
- **A restart** took 0.3 seconds, the store's close included, and the store had what was written before it.
- **The REPL**, run as root with the command above, attached to it.
- .NET with its SDK takes 629 MB in `/opt/dotnet`.

Measured on zbook, 2026-11-28, at `c86ab1e8`, with the unit's `Type`, `Restart`, `RestartSec` and `TimeoutStopSec`
on a transient user unit (`systemd-run --user`) and a store of its own:

- **The start:** the journal says `Ready.` once the store is open and both endpoints listen; it answered over HTTP
  4.8 seconds after `systemd-run`, a first start of a Debug build.
- **A kill:** after SIGKILL the journal says `Main process exited, code=killed, status=9/KILL` and `Scheduled restart
  job, restart counter is at 1`. It answered again 6.2 seconds after the kill, with what was written before it: the
  store's log says `Recovered 1 records from WAL`.
- **A stop:** `systemctl stop` sent SIGTERM; the journal says `mercuryd stopped.`, the store's log ends with
  `mercuryd stops, process <pid>`, and the unit was inactive, not failed, 0.25 seconds later, with no query in
  progress.
- **A start that fails** (an address that is not the machine's): the journal says `Error: The HTTP endpoint cannot
  listen on http://192.0.2.1:<port>/sparql: Cannot assign requested address` and `status=1/FAILURE`, and systemd
  started it again every 5 seconds: 2 restarts in 13 seconds, the unit `activating` throughout.
- **The attach socket:** the store's log says where it is. On that scratch store the path was longer than a socket
  path may be, so it was `mercury-store` in the temporary directory (ADR-065 D6); on elite it is
  `~/.local/share/SkyOmega/stores/shared/mercuryd.sock`. From 1.10.0 (ADR-068 D3) it is `<store>/mercury.sock`,
  on elite `~/.local/share/SkyOmega/stores/shared/mercury.sock`, and a path too long fails the start, naming it.

Measured on zbook, 2026-12-29, as a process and not as a unit, on a port the system chose: a Debug build of the
change, on .NET 11.0.1, with certificates made with OpenSSL 3.5.5 under a root and an intermediate of its own, for
`localhost` and `127.0.0.1`:

- **An RSA key** (2048 bits, `BEGIN RSA PRIVATE KEY`) and **an elliptic-curve key** (P-256, `BEGIN EC PRIVATE KEY`)
  each served. curl 8.18.0, given the root, got 200 under `https://localhost` and under `https://127.0.0.1`; without
  the root it refused the certificate; in plain HTTP it got `Empty reply from server`.
- **TLS 1.3 and TLS 1.2** were each served (`openssl s_client`), and HTTP/1.1 was chosen for a client that offered
  HTTP/2 as well. **TLS 1.1 and TLS 1.0 were refused,** to a client set to offer them. That run was before
  Mercury named its versions, so it was this system's OpenSSL that refused. Since then mercuryd refuses them
  itself, and a test starts it under an OpenSSL configuration that allows them (ADR-070 Q8).
- **A certificate's file without the intermediate** served, and a client that trusts the root alone refused it.
- **An Ed25519 key** and **a key under a passphrase** each failed the start, with `Error: <file> holds no key that
  Mercury reads for the certificate in <file>` and exit 1.
- **SIGTERM** stopped it in order, exit 0.

Not yet run: the unit itself with a certificate, and the certificate's files under `/etc/mercuryd` as the user
`mercury`.

Measured on zbook, 2026-12-16, with `Type=notify` and `TimeoutStartSec=infinity` (Q6), on a transient user unit and
a store of its own, a Debug build of the change on `5135317e`, on .NET 10.0.16:

- **The start:** `systemd-run` returned once mercuryd said `Ready.`, 0.27 seconds after it was run, a start that made
  the store; systemd logged `Started` at the same moment. `systemctl status` said `Active: active (running)` and
  `Status: "mercuryd 1.10.1+5135317e… on .NET 10.0.16 at /home/bemafred/.dotnet/shared/Microsoft.NETCore.App/10.0.16"`.
- **A stop:** the unit inactive, its result `success`, its exit 0; the store's log ends with `mercuryd stops`.
- **A start that fails** (an address that is not the machine's): `systemd-run` ended 1 after 0.29 seconds, with
  `Job for … failed because the control process exited with error code`, and the unit waited to be started again.
- Under systemd the host's own lines are in systemd's format, each one line with its priority: the stack of a start
  that fails is one line in the journal.
