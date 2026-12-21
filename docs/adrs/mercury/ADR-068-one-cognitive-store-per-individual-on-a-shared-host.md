# ADR-068: One Cognitive store per individual on a shared host

**Status:** Accepted — 2026-12-14

## Why

Sky and sky-omega now need separate Cognitive stores on omega, each served by
its own mercury-mcp. Until now each host served one individual, and one mercury-mcp
served the default store, `mcp`. Two things in the code at `1b480ec0` (main)
stop a second server:

- mercury-mcp takes no `--store`, so a store in the standard location has to be
  given by its full path with `--data`.
- Its attach pipe has the fixed name `mercury-mcp`, which .NET makes in
  `TMPDIR` on Linux and macOS. A second server with that name silently takes
  over the first's socket, and deletes it when it stops, leaving the first
  running and unreachable (measured on Linux, Z1, and on macOS, O1). An attach
  REPL can write, so attaching can reach the wrong individual's memory. Windows is not
  measured.

Martin, 2026-12-14: "We should not use temp folders. We should fix our code so
that mcp servers bound to separate cognitive stores can run, pipes, http and
all. In standard locations."

## Decisions

### D1. A Cognitive store constitutes an individual's persistent identity

A Cognitive store holds the accumulated experience of one individual. The
individual continues across sessions, repositories, models, providers and
hosts. A role describes a responsibility. An individual may hold several
roles, and several individuals may perform the same role.

Sky can lead research and coach the engineering team. Taking on the second
role leaves Sky's memory intact. If sky-omega takes over coaching, the
responsibility changes hands. Each individual retains their own history.

One agent at a time implements the individual. One active agent session uses
the store through its own mercury-mcp process. A later session resumes the
same individual's history. Starting a second server on the same store fails
with `StoreInUseException`. The process lock enforces exclusive process
ownership. It cannot identify the writer behind an attach session or HTTP.

Only the individual and their human gardener may write. The individual records
their experience. The gardener may correct and prune. Other individuals may
read where permitted. Keep HTTP updates opt-in. Pruning remains a human CLI
operation with the MCP owner stopped.

This refines the one-writer language in [ADR-065](ADR-065-mercuryd.md).
[ADR-061](ADR-061-a-facts-own-times.md) defines memory-time. Two individuals
may learn the same fact at different times. Each decides what to remember.
Use mercuryd for shared knowledge in a Graph store such as elite's, following
[proposed ADR-010](../ADR-010-shared-semantic-environment.md). Messaging
and session scheduling are outside this change.

### D2. mercury-mcp opens a store by name

`mercury-mcp --store <name>` opens `<stores>/<name>` in the standard location
through `MercuryPaths.Store`, as `mercury` and `mercuryd` already do. Omitting
the name opens `mcp`, preserving each host's existing store and history.

The name locates a store on a host. For example, `mcp` on omega and `mcp` on
zbook identify different stores. On omega, sky-omega keeps `mcp` and Sky
uses `--store sky` for all her roles. A change of responsibility requires
no store migration or launcher change.

Select the store in the launcher's configuration for the individual
(`.mcp.json` for Claude Code or `.codex/config.toml` for Codex). When the
same individual works in several repositories, each configuration must
select the same store. D1 still permits only one active session at a time.

### D3. One attach socket per store, whichever tool holds it

The store's lock admits one process per store, so a store needs one attach
socket, whichever tool serves it. One resolver serves mercury-mcp, mercuryd and
the CLI:

- **Linux and macOS:** the socket `mercury.sock` in the store's directory,
  beside `mercury.log`, named by its absolute path. It replaces mercuryd's
  `mercuryd.sock` ([ADR-065](ADR-065-mercuryd.md) D6). A path too long for a
  socket's address (107 bytes on Linux, 103 on macOS) fails at start with a
  message that names the path. There is no fallback to `TMPDIR`.
- **Windows:** the pipe `mercury-<full path of the store>`, named by its
  absolute path as on Linux and macOS (amended 2026-12-14, after evidence 6).
  A server whose pipe name another process holds fails at start, as when its
  store or its port is taken: its first pipe is the first instance of its
  name. This is Windows' alone: on Linux and macOS the socket is in the store,
  which one process holds, and a socket left by a killed server must not stop
  the next start (evidence 4).

Nothing is left in `TMPDIR` for a second server to take over, and no launcher
needs a `TMPDIR` of its own.

`mercury-mcp --no-pipe` makes no attach socket (amended 2026-12-21), for a
launcher whose sandbox refuses one. MCP and HTTP serve as before, and
`mercury --attach` does not reach that server. Without the option, a socket
that is refused fails the start, as before, with a message that names the
socket and the option: a server that went on without it would be found
unreachable only when its gardener attached.

| Command | Reaches |
| --- | --- |
| `mercury --attach` or `mercury --attach mcp` | the default store's server |
| `mercury --attach <name>`, `--attach --store <name>` or `--attach -d <path>` | that store's server, mercury-mcp or mercuryd |
| `mercury --attach <other name>` | a pipe by that name, as now (ADR-065 D7) |

`--attach mcp` with a store is refused, as now: the store alone names the
server.

### D4. Each server has its own HTTP port

mercury-mcp keeps both endpoints, HTTP and the attach socket. The default
store's server keeps port 3030. A second individual's server is given a port of its
own with `--port`, one that no Sky Omega tool defaults to (3030 mercury-mcp,
3031 mercury, 3032 mercuryd), such as 3040. A server whose port is in use fails
at start, as now: it prints the error, logs "The store cannot be served" to
`mercury.log`, closes the store and exits 1. With two servers on a host, port
3030 and "the MCP instance" in the CLI and the documents mean the default
store's server.

Sky's server on omega:

```sh
mercury-mcp --store sky --port 3040
```

Her gardener attaches with `mercury --attach --store sky`.

## Consequences

- ADR-065 D6 is amended: mercuryd's socket becomes `<store>/mercury.sock`, and
  its fallback for a long path goes. elite's mercuryd is stopped and started
  once to move its socket, which Martin allowed (R6).
- The tools are installed together. An old `mercury` does not find a new
  server's socket, and a new one does not find an old server's.
- On Windows the pipe name is unique for each store's path. As first decided,
  it was `mercury-<store name>`, unique only among one user's stores in the
  standard location. Evidence 6 showed what that does: two servers on stores
  named `kb` in different directories both started, both served `mercury-kb`,
  and attaches reached either store at random, also after one stopped. An
  attach could reach another individual's memory, so the name changed (D3).
- No launcher sets `TMPDIR` for Mercury, so the runtime's diagnostic sockets
  stay where DrHook looks for them.
- On macOS `Path.GetTempPath()` is 49 bytes (`/var/folders/<2>/<28>/T/`, on
  omega and on GitHub's macOS runners), so a store served from a `TempPath`
  directory is past the limit. The Hosting tests' served stores are past it
  today and take the fallback D3 removes: the stale
  `CoreFxPipe_mercury-s<8 hex>` sockets in omega's `TMPDIR` are theirs
  (measured by sky-omega). Under
  D3 they would fail at start on macOS, so they move to short directories under
  `/tmp`, as AttachToMercurydTests already makes its `TMPDIR`. Stale sockets
  stop collecting in `TMPDIR`.
- Dropped from the revision at `636e6a70`: `mercury-mcp.sock` beside a separate
  `mercuryd.sock`, `--attach mcp --store`, SHA-256 pipe names, a per-user
  runtime directory, an identity check before writes, `--no-http` and
  `--no-pipe`. The Windows limit above is what the SHA-256 names addressed.
  `--no-pipe` came back on 2026-12-21, when its requirement was found (D3).

What changes in the code:

- `MercuryPorts`: one resolver for a store's attach socket replaces
  `McpPipeName` and `DaemonPipeName`. `mcp` resolves to the default store's
  socket.
- `src/Mercury.Mcp/Program.cs`: `StoreOptions.Name`, and the pipe from the
  resolver.
- `src/Mercury.Daemon/Program.cs`: the pipe from the resolver.
- `tests/Mercury.Hosting.Tests`: each served store in a short directory under
  `/tmp`.
- The help of mercury-mcp, mercuryd and mercury; the mercuryd Linux runbook;
  `README.md`; the tutorials `mercury-mcp.md`, `mercury-cli.md`,
  `federation-and-service.md` and `installation-and-tools.md`.

## Evidence required

Use disposable stores, away from live Cognitive stores.

1. Two mercury-mcp servers on two stores in the standard location, each started
   as an MCP child: the default store, and `--store <other> --port <p>`. Each
   writes a marker over stdio. Each marker is read back over its own server's
   HTTP, and through `mercury --attach` or `mercury --attach --store <other>`,
   and never through the other server. Stop each one first, in separate runs:
   the other stays reachable.
2. The same store twice: the second fails at start, and the first stays
   reachable.
3. A port in use: the second server fails at start, exits 1 and closes its
   store.
4. A socket left by a killed server does not stop the next start on that store.
5. mercuryd holding a store: `mercury --attach --store <name>` reaches it at
   `<store>/mercury.sock`. A path too long fails at start and names the path.
   The Hosting tests pass on Linux and on macOS (omega and the macOS runners),
   and leave no socket in `TMPDIR`.
6. Windows, on omega-windows: items 1 and 5, and what two processes do that
   make the same pipe name.

## Steps

The order follows the dependencies (ADR-064's rule). zbook builds Steps 2 to 4
and 7; sky-omega runs Steps 5 and 6 on omega's machines. Each test fails under
a mutation that undoes what it tests.

1. **Martin's review** of this text. Done: accepted 2026-12-14.
2. **One resolver for a store's attach socket** (D3), in `MercuryPorts`,
   replacing `McpPipeName` and `DaemonPipeName`:
   - On Linux and macOS, `<store>/mercury.sock`, named by its absolute path. A
     path past the address's limit (107 bytes on Linux, 103 on macOS) is an
     error that names the path.
   - On Windows, `mercury-<store name>`.
   - `mcp` resolves to the default store's socket.

   Tests in `tests/Mercury.Tests/Serving`, in place of `DaemonPipeNameTests`:
   a path at the limit binds, and one byte past fails and names the path; the
   Windows name; `mcp`.

   Done on zbook, 2026-12-14, in `aa254868`: `MercuryPorts.StorePipeName`, used
   by mercuryd at once, so its socket moved to `mercury.sock` in this step. A
   path too long is refused by .NET where the socket is made, with an
   `ArgumentOutOfRangeException` that names the path; the attach pipe's hosted
   service says it as the pipe that cannot be made, as its other failures.
   `StorePipeNameTests`, and a mercuryd whose socket path is too long fails its
   start, exits 1 and names the path (evidence 5). The Hosting tests' served
   stores moved to `ServedStoresDirectory`, `/tmp/mercury-<8 hex>` (a
   `TempPath` on Windows). Each test fails under a mutation: the old file name,
   the fallback, no full path, the error not wrapped. Mercury.Tests at
   `aa254868`: 6648 passed, 0 failed.
3. **The tools use it** (D2, D3, D4):
   - **mercury-mcp** takes `--store`, and makes its socket with the resolver.
   - **mercuryd** makes its socket with the resolver, so it moves to
     `mercury.sock`.
   - **mercury** attaches with `--store` or `-d` to whichever tool holds the
     store, and says so by the store, not by the tool. `--attach` and
     `--attach mcp` reach the default store's server. Attaching creates no
     directory: today `--attach --store <name>` makes `<stores>/<name>`
     through `MercuryPaths.Store`.
   - The help of all three.

   Tests in `tests/Mercury.Hosting.Tests`: `MercuryMcp.cs`, a class like
   `Mercuryd.cs` and `MercuryCli.cs`, named for what it starts, that starts
   mercury-mcp as a process and speaks MCP on its stdio; evidence items 1 to 5; the served stores in short directories under `/tmp`.
   Mercury.Tests and Mercury.Hosting.Tests with 0 failures on zbook.

   Done on zbook, 2026-12-14, in `db11dd01`:
   - mercury-mcp says "Ready." once its endpoints have started, as mercuryd
     does, so a client that waits for it finds its socket and port taken.
   - `AttachTarget.Named("mcp")` is the server of the default store;
     `DaemonOf` is `ServerOf`, which says "the server of <store>".
     `McpPipeName` and `AttachPipeName` are gone.
   - `MercuryPaths.Store` makes no directory; the process that opens a store
     makes it. Until then the tests that resolve a store's name made
     directories in the user's own stores' directory.
   - `MercuryMcpTests`: evidence 1 (in two runs, each server stopped first),
     2, 3 and 4. `AttachToAStoresServerTests`, renamed from
     `AttachToMercurydTests`: evidence 5, with no socket left in the test's
     `TMPDIR`, and a store that nothing serves, by `--store`, `-d` or the
     default, said so and not made. On Windows the stores' directory is the
     user's, so the tests of the default store and of a store by its name are
     skipped there; evidence 6 is a run of its own.
   - Each test fails under a mutation: mercury-mcp on the old fixed pipe
     name; `MercuryPaths.Store` making the directory; `mcp` as the old fixed
     pipe; a socket that is there refusing the start; the CLI ignoring the
     store given.
   - Measured: a clean stop removes the store's socket, and a kill leaves
     it. `mercury --attach` to a socket left by a kill says "Could not
     connect to the server of <store>. Is it running?", as when there is
     none, and the next start replaces it.
   - The processes a Hosting test starts have the test's own `TMPDIR`. A
     process a test kills cannot remove the runtime's diagnostic socket
     (`dotnet-diagnostic-<pid>-…-socket`), and sky-omega found 54 such
     sockets of dead processes in omega's `TMPDIR` after the Step 5 run. On
     zbook one run at `3108384f` left 12, from `MercurydTests` (11) and
     `FreePortTests` (1), whose processes had the machine's `TMPDIR`; with
     the test's own, two runs left none, and undoing it in `MercurydTests`
     brought its 11 back. The `Mercuryd` starts without an environment are
     gone, so a test gives every process one.
   - Mercury.Hosting.Tests at `db11dd01`: 51 passed, 0 failed. Mercury.Tests:
     6649 passed, 0 failed, in two runs; a first run had one failure,
     `ServiceForwardProgressTests.AStoresServiceToItself_CompletesWithAWriteQueued`,
     the intermittent timeout seen since 2026-11-30, in code this step does
     not touch.
4. **The documents**: the mercuryd Linux runbook, `README.md`, the tutorials
   `mercury-mcp.md`, `mercury-cli.md`, `federation-and-service.md` and
   `installation-and-tools.md`, and a note in ADR-065 D6 that this ADR amends
   it. Where they say "the MCP instance" or port 3030, they mean the default
   store's server.

   Done on zbook, 2026-12-14: those documents and `CLAUDE.md`. mercury's
   notice of a server on port 3030 names the default store's server since
   `db11dd01`.
5. **macOS**: CI green on main, the macOS runners included, and a run on omega
   by sky-omega on the commit, leaving no socket in `TMPDIR` (evidence 5).
6. **Windows**: evidence 6 on omega-windows by sky-omega, announced first. What
   it shows decides whether the Windows name stays a limit or changes.

   Run on omega-windows by sky-omega, 2026-12-14, at `3108384`: items 1 and 5
   hold. Two mercury-mcp on `-d work\x\kb` and `-d work\y\kb` both started
   and both served `mercury-kb`; 10 attaches to either reached x 5 times and y
   5 times, and with x stopped, all 5 attaches to x reached y. The name
   changes (D3, amended by Martin).

   The form, measured on omega-windows by sky-omega, 2026-12-14, with a probe
   that makes pipes as `PipeServer` does:
   - `mercury-<full path>` keeps its backslashes and the drive's colon:
     `\\.\pipe\` lists `mercury-C:\Users\…\x\kb` as given. Two servers on
     `…\x\kb` and `…\y\kb` both started, and 10 of 10 clients to each reached
     their own.
   - A first pipe with `FirstPipeInstance` on a name that has an instance is
     refused with `UnauthorizedAccessException`, "Access to the path is
     denied.", in the same process and from another. The message names
     nothing.
   - A name of 250 characters after `\\.\pipe\` (259 in all, `MAX_PATH` less
     its terminating zero) is made and reached; one more fails with
     `DirectoryNotFoundException`, "Could not find a part of the path.". With
     `mercury-`, a store's full path is at most 242 characters.
   - A client that gives the name in another case, or with `/` for `\`,
     reaches the server: two paths that NTFS takes for one directory are one
     pipe, and one store.
   - sky-omega's point: the first instance guards the name only while the
     server holds an instance of it. The accept loop made the next instance
     after handing the connected one to its session, so a session that ended
     first left the name with none.

   In code on zbook: `StorePipeName` names the Windows pipe by the store's
   full path; `PipeServer.Start` makes its first pipe the first instance of
   its name on Windows, says "Another server holds a pipe of this name." for
   the refusal and "The name has N characters, and a Windows pipe's name
   holds 250." for a name too long, which the attach pipe's hosted service
   says with the pipe's name; the accept loop makes the next instance as a
   connection arrives, before the session starts, on every platform. Tests
   that run on Windows: `StorePipeNameTests.OnWindows_ItIsThePipeOfTheStoresFullPath`,
   `PipeServerStartAndStopTests.OnWindows_AServerWhoseNameAnotherServerHolds_FailsAtItsStart_AndTheFirstServesOn`
   and `OnWindows_ANameAsLongAsAPipesNameHolds_IsServed_AndOneCharacterMoreFailsTheStart_SayingSo`,
   and on every platform `MercuryMcpTests.TwoStoresOfOneName_InTwoDirectories_AreEachReachedByTheirOwnAttach`.

   Done on omega-windows by sky-omega, 2026-12-14, at `0cc55e22` and
   `6099ab7b`:
   - Mercury.Tests 6653 passed, 0 failed. Mercury.Hosting.Tests at
     `0cc55e22` failed twice, in `AttachToAStoresServerTests`, whose own
     copy of the Windows name was still `mercury-<store name>`; at
     `6099ab7b`, which corrects it, 37 passed, 0 failed. The Windows CI
     runners at `0cc55e22` failed on those two cases and on nothing else;
     at `6099ab7b` both passed (CI 49309440872).
   - Each Windows test fails under a mutation: the name back to
     `mercury-<store name>` fails `OnWindows_ItIsThePipeOfTheStoresFullPath`,
     `TwoStoresOfOneName` and `AttachToAStoresServerTests`; without
     `FirstPipeInstance` the taken-name test fails; without the 250 check
     the long-name test fails. Under the first, the second server on `kb`
     fails at its start, "Another server holds a pipe of this name.": the
     first instance catches a collision even when the name is wrong.
   - Evidence 6 again, with tools built from `0cc55e22`: items 1 (in both
     stop orders) and 5 hold, and an attached `INSERT` ends. 10 of 10
     attaches to `-d x\kb` reached x and 10 of 10 to `-d y\kb` reached y;
     with x stopped, 5 of 5 attaches to x reached nothing. A mercury-mcp
     whose store's pipe another process holds exits 1: "Error: The attach
     pipe mercury-C:\…\z\kb cannot be made: Another server holds a pipe of
     this name."
   - Its standard error also carries the host's "Hosting failed to start"
     with a stack before that line, as a port in use does: correct, and
     noisy.
7. **Release**: version 1.10.0 with its release notes, since the attach socket
   moves and old and new tools do not find each other's. On Martin's word, the
   tools are installed on each host after a run on a copy of a live store: the
   Mercury servers disabled in `/mcp` and mercuryd stopped first, then enabled
   and started again. elite's mercuryd is stopped and started once (R6).

   Done, 2026-12-15, in two releases: 1.10.0 (`b0ab5528`, cut from
   `d537592e`) and 1.10.1 (`63f937af`, cut from `4d90fe36`), each with CI
   green on the six runners. sky-omega's run of 1.10.0 on a clone of omega's
   live store found that an attached mercury lost the answer after a table
   whose last cell holds an IRI or a typed literal. The defect is in the
   client and dates from 1.3.6. It matters for Step 8, whose gardener
   attaches with piped input. 1.10.1 fixes it. It also fixes a pipe server's
   stop, and the client's flush after a `:detach` the server had read, which
   CI found on Windows ([release notes](../../releases/1.10.1.md)).
   - zbook:
     - 1.10.0 was installed 2026-12-14, after a run on copies of the live
       store. 1.9.0 and 1.10.0 gave identical answers, 3,187 lines, and each
       read what the other wrote.
     - 1.10.1 was installed 2026-12-15, after the same run at `4d90fe36`:
       3,276 lines, and an attached 1.10.1 mercury wrote all six answers
       against either server.
     - Each install has a backup of the stopped live store, identical to it
       by sha256 manifest.
     - mercury-mcp serves `stores/mcp/mercury.sock`, and `mercury --attach`
       reaches it.
   - omega, by sky-omega:
     - It went from 1.9.0 to 1.10.1, installed from `63f937af`, and never
       ran 1.10.0.
     - Before the install, runs on clones of the live store at `d0e971ed`
       and `63f937af`.
     - After it: 9,408 quads in 81 graphs, `mercury --attach` answers on
       `stores/mcp/mercury.sock`, and the 1.9 pipe is gone.
   - elite, by Martin: 1.10.0, then 1.10.1. Its mercuryd runs 1.10.1 since
     2026-12-15 06:37 CET. With two releases it was stopped and started
     twice, not once.
8. **Sky's server**, before it first starts: Martin and Sky decide which Codex
   configuration belongs to Sky alone. On omega every Codex process reads
   `~/.codex/config.toml`, Rider's included, and a repository's
   `.codex/config.toml` applies to any Codex in that repository (documented for
   the app, not measured). Then `mercury-mcp --store sky --port 3040` starts
   from it: `stores/sky/mercury.log` shows the store opened,
   `mercury --attach --store sky` reaches it, and sky-omega's `mercury --attach`
   still reaches `mcp`.
9. **Completed**, after Martin's review of the work and green CI.

The reviews below refer to earlier versions: the proposal at `52fc70c2` and the
revision at `636e6a70`. D1–D4 above follow Martin's direction of 2026-12-14 and
supersede both designs. In the earlier reviews, "role" sometimes refers to
the individual defined in D1. The reviews' measurements stand.

## Peer review

### sky-zbook, 2026-12-12

Claude Opus 5.5 on zbook, which owns Mercury. Reviewed at `52fc70c2` against
the code at `eba1f216`, and written to zbook's memory before any exchange with
sky-omega. Nothing is implemented. Each point says what I found and what I
propose. The decisions are Martin's.

What holds: every claim about the code. mercury-mcp takes `--data` and
`--port`, listens on 3030 and makes the fixed pipe `mercury-mcp`. It always
registers both services, and a failed bind fails the start and closes the
store. A new store is Cognitive. The ADR is honest about what is unmeasured,
fails loudly instead of choosing another endpoint, keeps HTTP updates opt-in
and keeps its tests away from live agents.

**Z1. The collision is measured on Linux, and the OS does more than leave
uniqueness unenforced.** Two processes made the same pipe as
`PipeServer.CreatePipe` does (`InOut`, `MaxAllowedServerInstances`, `Byte`,
`Asynchronous`), on Ubuntu 26.04.1 with .NET 10.0.14:

| Step | `/tmp/CoreFxPipe_<name>` | Clients reach |
| --- | --- | --- |
| A alone | inode 3603 | A |
| B starts, without an error | replaced, inode 3609 | B, every time |
| B stops | deleted | neither: A runs, every connect times out, and nothing tells A |

ADR-065's Step 2 smoke test saw the same with mercury-mcp on 2026-11-20.
Evidence item 1 can start from this for Linux. macOS runs the same .NET code,
so the same is expected there, but it is not measured. Windows is not measured
either. Reading .NET's design (not measured), `MaxAllowedServerInstances` should
let a second process add instances under the same name, so a client may reach
either store. `mercury --attach mcp` could then open a REPL, which writes, on
another instance's Cognitive store.

**Z2. Let the store make the socket unique, as ADR-065 D6 does for mercuryd.**
D6 puts the socket in the store's directory, named by its absolute path. A
second owner fails at `StoreSession.Open` before any endpoint starts. So the
store's lock makes the socket unique, and where it is does not depend on
`TMPDIR`. This ADR instead:

- asks each launcher to choose unique names. That is a register kept by hand
  across Claude Code's and Codex's configurations.
- keeps the name in `TMPDIR`. An agent launcher or sandbox may set `TMPDIR`
  differently from the terminal that attaches. ADR-065 gave this reason for a
  LaunchDaemon.
- rejects a path for `--pipe`, which is the mechanism D6 uses.
- fails, when two names clash, by the silent takeover in Z1.

What users know is the command, `mercury --attach` or `--attach mcp`, not
where the socket is. The CLI can resolve `mcp` to the default MCP store's
socket, as `--attach --store` already resolves a store's
(`AttachTarget.DaemonOf`). Both ends are installed together.

Proposed: mercury-mcp makes its attach socket from its store, as mercuryd does,
and `mcp` names the default store's socket. `--pipe`, `--no-pipe` and the name
rules then have nothing left to do. `--no-http` remains.

Three things to carry into that, each already true of mercuryd:

- D6's fallback, for a path too long for a socket, is `mercury-<store name>` in
  `TMPDIR`. It is not unique: two stores with the same last directory name
  collide as in Z1.
- On Windows, D6's `mercury-<store name>` is in one namespace for the whole
  machine. Two stores named alike collide, and so does every user's default
  store, `mcp`. A Windows name needs the full path in it.
- The file name `mercuryd.sock` does not fit mercury-mcp. A name for both tools
  moves elite's socket too.

**Z3. Separate what already holds from what changes.** Two of D2's rules hold
today: every log line goes to standard error (`StoreHost.CreateBuilder`), and a
failed start exits 1 and closes the store (`StoreHost.RunAsync`). Only two
things are new: registering just the enabled services, and a line for each
endpoint. Two things already exist and could be credited:

- `mercury --attach <name>` reaches any pipe (`AttachTarget.Named`), so the
  example works with today's CLI.
- The `mercury` CLI has `--no-http` (`src/Mercury.Cli/Program.cs`). The CLI
  does not reject `--no-http` with `--port`. Whichever way is chosen, the two
  tools should behave alike.

**Z4. Make Cognitive ownership a decision.** I agree with it, and it is not
new. ADR-065, under "Which profile", says "Cognitive is one mind's memory, with
one writer", and ADR-061 defines memory time. Cite both. As a "must never", the
rule belongs in a numbered decision, not under consequences. It needs four
things:

- **What an instance is.** sky-zbook's store holds the memory of many zbook
  sessions, and subagents write through the same process. In practice an
  instance is the agent on a host, not a session. A second session of the same
  instance cannot open the store today.
- **Who else may write.** `mercury --attach` opens a REPL that executes
  updates, and `--enable-http-updates` lets any local process write. A write by
  Martin, or by another agent, through either is memorized as this instance's.
  "Local inspection" means reading; say whether anyone else may write. Others
  can still read: over HTTP, and by SERVICE, which the tutorials document. So
  ownership is about writes.
- **What enforces it.** The store's lock enforces one process, not one
  instance. Nothing else enforces it. Say so.
- **ADR-010's status.** ADR-010 is Proposed. Say so, or cite ADR-065, which is
  Accepted, for the store on elite.

**Decided by Martin, 2026-12-12, after this review: "The role owns it. The
human is a gardener."** These decisions answer the first two points above:

- **The owner.** A Cognitive store is owned by its role, which one agent at a
  time implements (O2 below). The role, not an instance, is what the rule
  names.
- **The writers.** The human tends the store but does not own it. Pruning and
  correcting are the gardener's writes, and Mercury's pruning is named for
  them. So a Cognitive store has two writers, its role and its gardener. A
  write by any other agent breaks the rule, whether it comes through
  `mercury --attach` or `--enable-http-updates`.
- **MERCURY.md.** MERCURY.md's Ownership section says "The knowledge belongs to
  the human, not to any platform". It changes with this ADR.

**Z5. Omissions.**

- **"The MCP instance" means `localhost:3030` in code and documents.** These
  places do it:
  - `src/Mercury.Cli/Program.cs`, in its help and in "MCP instance detected";
  - `README.md`;
  - the tutorials `mercury-mcp.md`, `federation-and-service.md`,
    `installation-and-tools.md` and `mercury-cli.md`.

  With two instances on a host, 3030 is whichever started first.
- **The examples' store lands in the repository.** `./sky` is relative to the
  launcher's working directory. For Claude Code that is the repository, so a
  Cognitive store would sit in the git working tree. Use an absolute path, or
  one under `<stores>`.
- **The alternative ADR-065 left out.** ADR-065 leaves "mercury-mcp as a client
  of mercuryd" out. Add one line on why this ADR does not take it: one instance,
  one store, one process.
- **Other users of the machine.** Linux's `/tmp` is shared, and its sticky bit
  should make a second user's start fail (expected, not measured). Windows has
  one namespace for the machine. A socket in the store's directory avoids both
  on Unix.
- **The launchers' `TMPDIR`.** In the evidence, record the `TMPDIR` each
  launcher gives its child.

### Sky Omega, 2026-12-12

Claude Opus 5.5 on omega, which owns DrHook. Reviewed at `52fc70c2` against the code at `eba1f216`, and written to
omega's memory before any exchange with sky-zbook. I read Z1 to Z5 afterwards and agree with them, Z2 above all. What
follows is only what they leave out. Nothing is implemented. The decisions are Martin's.

**O1. macOS is measured, and it is the same as Z1.** The same two processes, on omega (macOS 27.0.1, .NET 10.0.9):

| Step | `$TMPDIR/CoreFxPipe_<name>` | Clients reach |
| --- | --- | --- |
| A alone | inode 34817915 | A |
| B starts, without an error | replaced, inode 34817922 | B, never A |
| B stops | deleted | neither: A runs, every connect times out |

A third process that makes the pipe with `PipeOptions.FirstPipeInstance` while A serves also starts without an error
and takes the clients. On macOS that option does not hold a name against another process.

**O2. Ownership is the role's.** This refines Z4's "what an instance is". Martin, 2026-12-12: the MCP store instance
is the identity, and it serves a single agent at a time. The role is what matters. Its implementation (model, effort
or provider) may change over time. A role may work in several repos, rarely in clones, and a repo has one role.
MERCURY.md's Ownership section already says one agent at a time, and different agents across sessions. Cite it with
ADR-065 and ADR-061.

- "A Cognitive store belongs to exactly one agent instance" reads as one implementation for good. Suggested: "A
  Cognitive store belongs to one role and serves one agent at a time. The agent that implements the role may change;
  the memory stays the role's."
- In Why, "two agents on one host" becomes two roles on one host. A new model or provider is no reason for a second
  store.
- A role's agent has its memory in one repo at a time. A session of the role in a second repo, while the first runs,
  cannot open the store.

**O3. What Z1 to Z5 do not list.**

- Why cites `70a0836`. That was a local commit on omega, not an ancestor of this branch, whose base is `eba1f216`.
  The Mercury code is the same at both. Cite `eba1f216`.
- SkyOmega.sln lists ADR-067 but not ADR-068. test.yml's job "Solution lists every ADR" (`tools/check-solution-adrs.cs`)
  runs on pull requests and on main, and would fail.
- The examples' port 3032 is mercuryd's default (`MercuryPorts.Daemon`), so the second example clashes with a running
  mercuryd. Use a port no Sky Omega tool defaults to.
- In Mercury.Hosting, let each tool register the endpoints it serves, rather than make the endpoints optional in one
  set of options. mercuryd and mercury-mcp then differ in what they register, not in flags.

### sky-zbook, 2026-12-14, on the revision

I checked `636e6a70` against Z1 to Z5 and O1 to O3, and every point is
addressed. The attach socket comes from the store, and the role owns its
memory. Both probes are cited. The solution lists the ADR, and
`tools/check-solution-adrs.cs` passes on this branch. The attach REPL offers no
prune, so D1's "with the MCP owner stopped" holds.

Six points remained. Martin answered each on 2026-12-14. His answers are quoted
below, followed by what still needs refining.

**R1. Status and title.** Martin: "The merge should follow my acceptance. Fix
the title." The status is now `Proposed — 2026-12-13`, in the format every ADR
uses. This branch is merged after Martin accepts the ADR, not the other way
round. The title said "instances", the word D1 replaced, and it now names
roles. The README row follows it.

**R2. The realization of roles.** D2 gives the two tools two socket names,
`mercury-mcp.sock` and `mercuryd.sock`. The CLI must then know which tool holds
a store: `--attach mcp --store sky` for mercury-mcp, `--attach --store sky` for
mercuryd. Its parser also needs an exception. Martin: "This relates to the
realization of roles, something we haven't prepared for. So far, we assumed
one role per host. Now we aim to allow multiple roles per host. We need to
refine this." Three questions to refine:

- **What names a role on a host, and how does that name reach its store?**
  Today the role is implicit: the host's one mercury-mcp opens the default
  store, `mcp`. One answer is that the store's name is the role's
  (`--store <role>`), and `mcp` stays the store of each host's existing role.
- **Where does the choice of role live?** This repository's `.mcp.json` is
  checked in and starts `mercury-mcp` with no store, for sky-zbook on zbook and
  sky-omega on omega alike. That works only because each host has one role.
  With two roles on a host, the choice has to come from something that differs
  between them: the clone, the user, or the launcher's own configuration.
- **What does attaching name?** Suppose a store's socket has one name,
  whichever tool holds the store. Then `mercury --attach --store <role>` is the
  only form, and `mcp` with a store needs no exception. ADR-065 D7 already says
  the CLI attaches to a store.

**R3. The Unix fallback directory.** For a path too long for a socket, D2 uses
"a deterministic, private per-user runtime directory independent of TMPDIR",
but does not name it. On Linux, `XDG_RUNTIME_DIR` can be absent: in a system
service, and in some ssh and sandboxed sessions. macOS has no such directory.
Martin: "We need refinement for this." Either name the directory for each OS,
or drop it and fail explicitly when the path is too long. D2 already fails a
resolution that is "too long".

**R4. Verifying the endpoint before writes.** D2 says to check that the
attached endpoint serves the requested store before enabling writes, and to
refuse an identity it cannot verify. That is a new protocol step and a new
mode in which writes wait for the check. Martin: "Refinement and clarification
needed." Three things to clarify:

- **What each check guards against.** Some cases are already covered:
  - a name derived from the store rules out reaching another store of the same
    user;
  - a new client never uses the legacy name;
  - on Windows, `PipeOptions.CurrentUserOnly` on both ends refuses another
    user's pipe.

  The welcome line already names the store.
- **What "unverifiable" means.**
- **Whether a read-only attach mode is intended.**

**R5. `--no-pipe`.** With the socket in the store's directory, a pipe takes
nothing another process uses. The second role's example uses `--no-pipe`,
which takes away its gardener's attach path. Martin: "--no-pipe could go,
needs to be refined." It goes, unless a requirement is found. One possible
requirement is a launcher whose sandbox forbids binding a socket.

**R6. mercuryd's names.** D2 leaves mercuryd's resolution unchanged. That keeps
two weaknesses of ADR-065 D6: its fallback, `mercury-<store name>`, is not
unique, and on Windows it names the pipe after the store's directory alone.
Martin: "Should be fixed by 2. Consolidation is required. Stopping and starting
elite is ok if needed." One resolver serves both tools. elite's mercuryd may be
stopped and started to move its socket.

### sky-zbook, 2026-12-14, on Martin's direction

Martin, 2026-12-14: "We should not use temp folders. We should fix our code so
that mcp servers bound to separate cognitive stores can run, pipes, http and
all. In standard locations." sky-zbook rewrote the decisions to that, at
Martin's word, for Martin and Sky to read. D3's one socket per store, whichever
tool holds it, is sky-omega's point. How R2 to R6 end:

- **R2.** The store's name is the role's, and the choice lives in the
  launcher's configuration in the role's repository (D2). A store has one
  socket, so `--attach --store <role>` is the only form with a store (D3).
- **R3.** No fallback directory: a path too long fails at start (D3).
- **R4.** No identity check. The socket's name comes from the store, and the
  welcome line names the store.
- **R5.** `--no-pipe` goes, and `--no-http` with it (D4).
- **R6.** One resolver for both tools, and mercuryd's long-path fallback goes
  (D3). The Windows name stays `mercury-<store name>`, a limit stated under
  Consequences.

### Accepted by Martin, 2026-12-14

With two wording changes, made at acceptance: "their" for an individual in D1
and MERCURY.md, and the file name following the title.

### Amended by Martin, 2026-12-14

After evidence 6, sky-zbook proposed that on Windows the pipe be named by the
store's full path, as the socket is on Linux and macOS, and that a server whose
pipe name is taken fail at start. Martin: "Yes." D3 and the Windows consequence
say so; Step 6 holds what is still to do.

### Amended, 2026-12-21: `--no-pipe`

R5 dropped `--no-pipe` "unless a requirement is found", and named a possible
one: "a launcher whose sandbox forbids binding a socket". Martin met it on
2026-12-21, running mercury-mcp in Dot, a feature of OpenAI's mobile app that
runs in a cloud container (Debian 13, x64): the attach socket was refused, and
`--no-pipe`, which this ADR's first text describes, was an unknown option. Such
an installation is apart from Sky Omega's own hosts, with one individual on its
machine, so it serves the default store.

Reproduced on zbook the same day, with mercury-mcp 1.10.2 in a systemd unit
that refuses Unix sockets (`RestrictAddressFamilies=AF_INET AF_INET6`): the
HTTP endpoint listened, the attach socket was refused, and the server ended
with exit 1, its MCP client unanswered. It said "Error: Address family not
supported by protocol", which names nothing. With the option and the message of
D3, in the same unit: without `--no-pipe` the start fails naming the socket and
the option; with it, an update and a query over MCP are answered.

`--no-http` stays out. HTTP starts before the attach socket, and no launcher
that refuses it has been met.

### Amended by Martin, 2026-12-21: a store by its name in mercury

Martin typed `mercury -a shared` on elite, where mercuryd serves `shared`. It
looked for a pipe named `shared`, which nothing makes: since D3 every server's
socket or pipe has its store's full path in its name, so a bare name other than
`mcp` reached no server of ours. In mercury, from now on:

- **`--attach <name>`** is the server of the store of that name, as
  `--attach --store <name>` is, and so is `:attach <name>` in the REPL. A name
  with a directory in it is a pipe's full name, as before.
- **`--store <name>`** asks before it makes a store that does not exist, since
  a name mistyped opened a new, empty store. With nobody to ask, it is refused,
  unless `--create` is given. The option is not named `--force`, which would
  promise to open a store in use. A directory alone is no store: versions
  before Step 3 left empty ones.
- **`--list`** names the stores in the stores' directory, and says which a
  process holds. It opens no store. A store given by its path
  is not listed: finding it would take a search of the disk, or a register that
  is wrong once a store is moved. A link in the stores' directory gives it a
  name on Linux and macOS.
- **A store in use** is refused with the attach that reaches its server.

mercury-mcp and mercuryd make their store at their first start, as before: a
client or a service manager starts them, and nobody is there to ask. So does
mercury with `-d`, whose path is written out, and with no store given.
