# Finding 144 — a target that rolled forward was reported on the .NET it was built for

**Status:** fixed 2026-12-23. The fault is in 1.11.0 and before.

## What was seen

A program built for .NET 10 that rolls forward (`RollForward` or `DOTNET_ROLL_FORWARD`) ran on 11.0.1, and `drhook_launch` answered
`lockedRuntime: .NET 10`. An attach to a program started with `dotnet` said `unspecified`.

## Why it matters

A debugger process can debug one major version of .NET (finding 86). DrHook keeps which one from the first target, and refuses another
up front. It read the version from the target's `runtimeconfig.json`, which says what the program asks for. A target that rolls
forward gets another one. The refusal and the reply both used the wrong number.

drhook-mcp starts a debugger worker for each session, so there only the reply was wrong. A host that debugs in its own process,
such as the integration suite, could have been let through to the failure the check is there to prevent.

## What changed

- The version comes from the runtime the target has loaded: its native module is mapped from
  `…/Microsoft.NETCore.App/<version>/`.
- Before a launch there is no such module. The `runtimeconfig.json` decides there, unless the target may roll past its major: by the
  command line (`--roll-forward`, `--fx-version`), the environment, or the file. Then the version is not known, and the launch is not
  refused.
- A self-contained program's runtime is in no such directory. The version is then what the file says, as before.
