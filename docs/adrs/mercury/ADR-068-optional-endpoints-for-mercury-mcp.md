# ADR-068: Independent roles on a shared host, each with its own Cognitive store

**Status:** Proposed — 2026-12-13

## Why

Sky and sky-omega now need separate Cognitive stores on omega. At `eba1f216`,
[mercury-mcp](../../../src/Mercury.Mcp/Program.cs) gives each child its own stdio
connection. Separate data paths and HTTP ports still leave both children
claiming the same attach pipe. In the Linux and macOS probes below, the second
process silently took new connections. When it exited the first process was
still running and unreachable. An attach client can write, so a mistaken
connection can change the wrong role's memory. Windows remains unmeasured.

## Decisions

### D1. A role owns its Cognitive memory

One agent at a time implements the role. Sessions, repositories, models,
providers and hosts can change without transferring ownership. The role
records its experience. Its human gardener may correct and prune. These are
the two authorized writers. Other roles may read where permitted. A store
lock enforces one owning process and cannot authenticate a writer using an
attach session or HTTP. Keep HTTP updates opt-in. Pruning remains a human
CLI operation with the MCP owner stopped.

This refines the one-writer language in [ADR-065](ADR-065-mercuryd.md).
[ADR-061](ADR-061-a-facts-own-times.md) defines memory-time. Two roles may
learn the same fact at different times. Publish common knowledge separately
in a Graph store such as elite's, following the direction of
[proposed ADR-010](../ADR-010-shared-semantic-environment.md). Each role
selects what to remember. One process per store suffices here. A daemon
adapter, messaging and session scheduling are outside this change.

### D2. Resolve attachment from the store

Acquire the store before binding. Both ends use one resolver. On Unix use
an absolute socket path inside the store (`mercury-mcp.sock`). Keep the
daemon's existing `mercuryd.sock` and daemon resolution unchanged. On Windows
and for overlong Unix paths use an MCP-specific name with a stable SHA-256
digest of the full canonical store path, scoped to the OS user. On Unix use
a deterministic, private per-user runtime directory independent of TMPDIR.
Check the encoded path length. Fail explicitly if resolution is ambiguous,
unsafe or too long. Never fall back to the directory basename.

Document path aliases, filesystem case rules and runtime directory selection
in the implementation tests. Resolve the same physical store consistently
from client and host. Never use a manually coordinated MCP pipe name.
Before enabling writes, verify that the attached endpoint serves the requested
store. Refuse a mismatch or an unverifiable identity.

| Proposed CLI command | Destination |
| --- | --- |
| `mercury --attach` or `mercury --attach mcp` | Default MCP store |
| `mercury --attach mcp --data <absolute-path>` or `--attach mcp --store <name>` | Specified MCP store |
| `mercury --attach --store <name>` or `--attach --data <path>` | Existing daemon target |
| `mercury --attach <other-name>` | Existing explicit pipe target |

Allow the explicit mcp selector with a store in the CLI parser. Reject other
named targets combined with a store. Upgrade CLI and MCP together. Older
clients use the old pipe and may reach an old host. Stop legacy hosts before
migration. A new client must never retry against the legacy global pipe.

### D3. Register each service independently

Keep stdio mandatory. Split [StoreHost](../../../src/Mercury.Hosting/StoreHost.cs)
registration so the MCP host can omit either listener and the daemon can
continue registering both. Preserve existing stderr logging, failed-start
cleanup and nonzero exit. Report the store and each enabled or disabled
endpoint on stderr. Never silently change a requested port.

Keep HTTP on localhost port 3030 by default and attachment enabled by default.
Add `--no-http` and `--no-pipe`. Reject HTTP updates with HTTP disabled.
Follow the CLI convention that an explicit port is unused with HTTP disabled.
Disabling both listeners removes two local entry points. It leaves outbound
SERVICE calls and the launcher's access intact.

Example for a second role on macOS after implementation:

```sh
store="$HOME/Library/SkyOmega/stores/sky"
mercury-mcp --data "$store" --no-http --no-pipe
```

For gardening via attachment, omit `--no-pipe` and use
`mercury --attach mcp --store sky` in a second terminal. For HTTP use an
available port such as 3040 instead of `--no-http`. Port 3032 is the daemon
default. Update CLI detection, help, README and the MCP, CLI, installation
and federation tutorials to distinguish a listening port from role identity.

## Implementation evidence required

1. Preserve the reviews below as baseline measurements. Characterize Windows
   separately. Record OS, runtime, user and launcher temporary directories.
   Use isolated disposable stores away from live roles.
2. Launch two actual MCP children. Initialize and write distinct markers over
   stdio. Verify reads, writes and reattachment reach the intended store
   through each enabled interface. Stop each child first in separate runs.
   The survivor must remain reachable. Restart and verify persistence.
3. Exercise all four listener combinations, conflicting flags, occupied ports,
   duplicate owners, stale sockets, mismatched identities and mixed versions.
   Check clean stdout, error reporting, release on failure and EOF.
4. Cover equal basenames under different parents, distinct users, differing
   TMPDIR values, aliases, Unicode length boundaries and Windows case rules.
   Verify unchanged daemon attachment and no writes to the wrong store.

The following reviews refer to the original proposal at `52fc70c2`. D1–D3
above supersede its design and retain the reviewers' evidence below.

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
