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
