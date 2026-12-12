# ADR-068: Each mercury-mcp process chooses its HTTP endpoint and attach pipe

## Status

**Status:** Proposed — 2026-12-12

## Why

Two agents on one host want independent Cognitive memories. Each launcher gives its
child a private MCP connection over standard input and output. A second store path
isolates the data, but leaves two other resources to consider.

At `70a0836`, [the MCP host](../../../src/Mercury.Mcp/Program.cs) accepts
`--data` and `--port`, defaults to port 3030 and passes the fixed pipe name
`mercury-mcp` to [StoreHost](../../../src/Mercury.Hosting/StoreHost.cs).
It registers both services. A failed HTTP bind fails startup. Choosing another
port still leaves a CLI client with no way to select between two identically
named pipes. The behaviour of two processes claiming that name has yet to be
measured on each platform. We need reliable selection regardless of whether the
second process starts.

[ADR-065](ADR-065-mercuryd.md) separates store ownership from access to a
running store. Keep that boundary. Each MCP process here owns a different store.

## Proposed decision

### D1. Keep stdio and make both local services optional

| Launch option | Effect |
| --- | --- |
| No new options | Preserve HTTP on the configured port (default 3030) and the existing mercury-mcp pipe. |
| `--no-http` | Skip the SPARQL HTTP listener. MCP queries and updates still work over stdio. |
| `--pipe <name>` | Use a caller-selected local pipe for `mercury --attach <name>`. |
| `--no-pipe` | Skip the CLI attach service. |

Reject `--no-http` with an explicit `--port` or `--enable-http-updates`, and
`--no-pipe` with `--pipe`, before opening the store. Reject missing or blank
names, paths and the reserved alias `mcp`, which the CLI maps to `mercury-mcp`.
Validate names against platform limits. Keep HTTP updates opt-in.

### D2. Make the launcher's choice observable

Register only enabled services in the shared hosting layer. Preserve existing
CLI and daemon defaults. Report the store path and each endpoint or its disabled
state on stderr. Reserve stdout for MCP. If a requested endpoint fails, fail
startup, identify the resource and release the store and any started services.
Never silently choose another endpoint.

The launcher assigns distinct names to concurrent pipes. Do not promise that
the OS enforces uniqueness. Keep `mercury --attach mcp` working for the
original instance. Automatically deriving every pipe from the store path, as
the daemon does, would change that convention for existing MCP users.

### Examples after implementation

Keep the first agent on the defaults. Launch a second with CLI inspection only:

```sh
mercury-mcp --data ./sky --no-http --pipe mercury-sky
# From a separate terminal
mercury --attach mercury-sky
```

For stdio alone, use `mercury-mcp --data ./sky --no-http --no-pipe`.
For a second HTTP listener, use `mercury-mcp --data ./sky --port 3032 --pipe mercury-sky`
when 3032 is free. These are alternative launches of the same store.

## Evidence required before acceptance

1. On macOS, Linux and Windows, characterize duplicate pipe names using disposable
   stores and different ports. Record startup results and which store answers
   repeated attachments. Use a test environment isolated from existing agents.
2. Start two real MCP children with separate stores. Complete MCP initialization,
   write a distinct marker to each over stdio and verify each sees only its own.
   Repeat with distinct ports and pipes. Verify each HTTP query and CLI attachment
   returns the intended marker, including the default `mcp` alias.
3. Exercise all four HTTP and pipe combinations. Verify disabled services never
   bind, stdio stays usable and diagnostics never corrupt protocol output.
4. Check contradictory options, an occupied HTTP endpoint and a second owner
   of the same store. Verify failed launches leave the first owner usable.
   Close stdin, restart and verify persistence and resource release.

## Consequences and limits

A Cognitive store belongs to exactly one agent instance. Its memory-time records
when that instance memorized or forgot something. Two instances may learn the
same fact at different times, and one may forget it while the other retains it.
They must never share a Cognitive store, even through a single serving process.

Shared knowledge belongs in the Graph store served by `mercuryd` on elite
([ADR-010](../ADR-010-shared-semantic-environment.md)). Publishing a fact there
makes it available to other instances. Each instance decides independently
whether and when to remember it. The shared graph needs no Cognitive profile.

A launcher can run a private memory without allocating a port or pipe. Operators
who want local inspection must configure distinct endpoints. Disabling a listener
does not restrict outbound SPARQL SERVICE calls or establish an access control
boundary.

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
