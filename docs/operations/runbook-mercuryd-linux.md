# Operational runbook: mercuryd as a systemd service on Linux

**Status:** In force since 2026-11-28 ([ADR-065](../adrs/mercury/ADR-065-mercuryd.md) Step 7)
**Audience:** Whoever installs, upgrades or stops mercuryd on a Linux machine; first elite, for the store `shared`

## TL;DR

mercuryd serves one store, over HTTP and its attach socket, until it is stopped (ADR-065). On Linux it is a systemd
system unit with `User=`, so it starts at boot with nobody logged in, and systemd starts it again when it fails. The
unit is [`src/Mercury.Daemon/Service/mercuryd.service`](../../src/Mercury.Daemon/Service/mercuryd.service), elite's:
the store `shared`, made with the Graph profile at the first start, on the tailnet's address and name, port 3032.

```bash
# as the user that runs it, in the checkout, at the release
./tools/install-tools.sh                     # mercuryd with the other tools, in ~/.dotnet/tools
# then, with sudo
sudo cp src/Mercury.Daemon/Service/mercuryd.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now mercuryd
```

## Before you start

- **Microsoft's .NET**, in `~/.dotnet`, not the distribution's ([Linux .NET runbook](runbook-linux-dotnet-runtime.md)).
  The unit sets `DOTNET_ROOT` to it, since a service gets no login shell's environment.
- **The tools at the release**, from a checkout of that commit ([test machines runbook](runbook-test-machines.md):
  commits, never patches). `mercuryd --version` names the commit.
- **No other process on the store.** A store has one process: while one holds it, a second that opens it is
  refused (`A store is served by one process.`), mercuryd's start too.
- **The tailnet is up** and its address is the one in the unit: `tailscale ip -4`. A start before the address is up
  fails, and systemd starts it again 5 seconds later.

## The unit

| Line | Why |
|---|---|
| `User=bemafred` | The store and its attach socket are that user's, under `~/.local/share/SkyOmega/stores/`. Whoever may read the store's directory may attach. |
| `Environment=DOTNET_ROOT=…` | The tools' launcher finds the runtime by it. |
| `ExecStart=… --store shared --profile Graph --listen 100.67.254.98 --listen elite.tail7f8646.ts.net` | The store of ADR-065 Q4. The profile applies only when the store is made; a store that exists keeps its own. Both addresses are the tailnet's (D4); requests are answered by the name they use. |
| `Type=notify` | systemd counts it started once the store is open and both endpoints listen: `systemctl start` waits for that, and fails, with the reason in the journal, when the start fails. `systemctl status` shows its status: its version and the .NET it runs on (Q6). From 1.10.2: an earlier mercuryd tells systemd nothing, and would stay `activating`. |
| `TimeoutStartSec=infinity` | The start lasts as long as the store's open, which replays the store's log after a crash. With a limit, a start that took longer would be killed and started again, and never serve. While the store opens, `systemctl status` says `activating (start)`. |
| `Restart=on-failure`, `RestartSec=5` | A start that fails exits 1 (D3), and is started again. |
| `TimeoutStopSec=120` | A stop lets the queries in progress finish, and a query's SERVICE call may wait up to 105 seconds. After 120, SIGKILL; the store's next open replays its log (ADR-058). |

For another machine or store, copy the unit under another name (`mercuryd-<store>.service`), and change `User=`, the
paths, `--store`, `--listen` and, for a second mercuryd on the machine, `--port`.

## Check that it serves

On the machine:

```bash
systemctl status mercuryd
journalctl -u mercuryd -b                     # its standard error: the store, the endpoint, "Ready."
tail ~/.local/share/SkyOmega/stores/shared/mercury.log
```

`systemctl status` says `Active: active (running)` once it serves, and shows its status, from 1.10.2:

```
Status: "mercuryd 1.10.2+<commit> on .NET 10.0.16 at /home/bemafred/.dotnet/shared/Microsoft.NETCore.App/10.0.16"
```

The version with the commit it was built from, and the .NET it runs on, from where. That .NET should be Microsoft's,
under the user's `~/.dotnet`, not the distribution's under `/usr/lib/dotnet`, and the newest patch installed there.
A patch of .NET is most often a security fix, and mercuryd runs on it only from its next start: after a .NET patch
is installed, `sudo systemctl restart mercuryd`, and the status names it. The journal keeps the `Runtime:` line of
each start.

From another machine on the tailnet:

```bash
curl -s http://elite.tail7f8646.ts.net:3032/sparql \
  --data-urlencode 'query=SELECT (COUNT(*) AS ?n) WHERE { ?s ?p ?o }' -H 'Accept: text/tab-separated-values'
curl -s http://elite.tail7f8646.ts.net:3032/sparql/update \
  -H 'Content-Type: application/sparql-update' --data 'INSERT DATA { <urn:s> <urn:p> "from zbook" }'
ssh -t elite mercury --attach --store shared  # the REPL, as the user the unit names
```

If the machine has a firewall that is on (`sudo ufw status`), let the tailnet reach the port:
`sudo ufw allow in on tailscale0 to any port 3032 proto tcp`.

## Stop, upgrade, remove

```bash
sudo systemctl stop mercuryd                  # SIGTERM: the store is closed, and the stop is in mercury.log
sudo systemctl disable --now mercuryd && sudo rm /etc/systemd/system/mercuryd.service && sudo systemctl daemon-reload
```

An upgrade stops it first: `install-tools.sh` refuses while a Sky Omega tool runs, mercuryd too, and names each one
with how to stop it. With a version it installs that release and builds nothing
([how](../tutorials/installation-and-tools.md#installing-a-release)); without one it builds the checkout.

```bash
sudo systemctl stop mercuryd
./tools/install-tools.sh 1.13.0               # as the user that runs it
sudo systemctl start mercuryd
```

From 1.10.2 the unit is `Type=notify` (ADR-065 Q6). The upgrade from an earlier release copies the unit too, after
the install: an earlier mercuryd tells systemd nothing, and under this unit its start would stay `activating`.

```bash
sudo systemctl stop mercuryd
./tools/install-tools.sh
sudo cp src/Mercury.Daemon/Service/mercuryd.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl start mercuryd
```

From 1.10.0 the attach socket is `<store>/mercury.sock`, the same for mercury-mcp and mercuryd (ADR-068 D3); before
it, mercuryd's was `mercuryd.sock`. `mercury --attach` looks for the socket of its own version: `install-tools.sh`
upgrades it with mercuryd.

Stop it before `mercury` opens the store to load, rebuild or convert: a store has one process.

## What it looks like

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
