# ADR-004: Omega — Terminal-First Mira Application and Under-Engineering

**Component:** Mira (interaction and presentation surfaces)

**Status:** Proposed — 2026-11-12; D7 (iPhone and iPad) added 2026-12-26; D8 (names, and the move into the solution) added 2026-12-30

**Related:** [Mira ADR-001 — Interaction Surface Architecture](ADR-001-interaction-surface-architecture.md); [DrHook ADR-012 — Debug-State Surfaces](../drhook/ADR-012-debug-state-surfaces.md)

**Evidence:** `poc/avalonia-term/` (cross-platform terminal proof of concept)

## Summary

Omega begins as a terminal, not as a predesigned IDE.

A terminal is typically a secondary panel in Visual Studio, VS Code, or Rider. In Omega, the terminal is the primary workspace. The first useful application should provide a consistent graphical terminal experience across Windows, Linux, and macOS while allowing each operating system's native shells and tools to run normally.

Omega may eventually become Sky Omega's development environment, but that outcome must emerge from demonstrated needs. It is not a requirement to construct an IDE, editor, debugger frontend, agent framework, or distributed orchestration layer in advance.

The guiding discipline is under-engineering:

> Under-engineering is the deliberate refusal to build what has not yet demonstrated a need to exist.

This is not lower engineering quality. It is less unnecessary engineering.

## Context

Sky Omega already provides substantial capabilities through existing command-line tools, MCP servers, and development workflows. Claude Code and Codex can inspect repositories, edit source code, execute builds and tests, and use Git from a terminal. Mercury supplies persistent semantic knowledge; DrHook supplies runtime observation. ssh, tmux, shells, and the .NET SDK already provide their own established capabilities.

A new graphical development environment need not reimplement any of them to be valuable.

### avalonia-term: the initial evidence

The avalonia-term proof of concept contains:

- `AvaloniaTerm.Core`: a self-contained VT/xterm terminal model and parser, with screen, scrollback, and input handling.
- `AvaloniaTerm.Pty`: Unix PTY and Windows ConPTY implementations, with terminal session management.
- `AvaloniaTerm.App`: an Avalonia desktop frontend with rendering, input handling, and tabs.
- `AvaloniaTerm.Tests`: a standalone console-based test runner, including terminal and PTY checks.

The POC targets .NET 10 and uses Avalonia 11.3. Its authoring-time README records an earlier validation state, before the GUI was built against real Avalonia and before the Windows/macOS paths were run. Subsequently, the POC was reported as working on Windows, Ubuntu, and macOS. The repository import should retain the original README for provenance and document the later validation explicitly, including host, SDK, shell, test command, and any remaining defects when those measurements are collected. A successful manual run is evidence of feasibility, not a claim of production readiness.

avalonia-term is an experimental starting point, not a mandate to preserve every implementation decision.

## Decision (proposed)

### D1 — Terminal first

The first Omega application shall be a graphical terminal whose primary function is to host ordinary command-line work. The terminal remains useful when no Sky Omega services or AI agents are running.

In particular, Omega must not require James, Lucy, Mercury, DrHook, Claude Code, Codex, or a network connection to start and operate as a local terminal.

### D2 — Consistent experience, native execution

Use a shared cross-platform user interface and terminal behavior while respecting platform-native process and shell mechanisms:

- Windows: ConPTY, running an installed shell such as PowerShell or cmd.exe.
- Linux: PTY, running the user's configured shell, commonly bash or zsh.
- macOS: PTY, running the user's configured shell, commonly zsh.

The goal is a consistent terminal experience, not an invented cross-platform shell. Omega should not conceal meaningful host differences or prescribe a particular shell.

tmux is optional. It can be used where available, locally on Unix, through WSL on Windows, or on a remote host accessed using ssh. Omega should neither depend on tmux nor implement a second multiplexer without a demonstrated need.

### D3 — Agent clients are ordinary terminal programs

Claude Code, Codex, and future command-line agent clients initially run exactly as other terminal applications do. No agent-specific integration or protocol is required for the first release.

Mercury and DrHook likewise remain independently executable tools or services. Omega does not become their owner or orchestrator merely by hosting a terminal in which they are used.

### D4 — Preserve avalonia-term as an independent POC

Import the existing source without a premature rewrite:

```
poc/avalonia-term/
├── AvaloniaTerm.slnx
├── Directory.Build.props
├── README.md
├── src/
│   ├── AvaloniaTerm.Core/
│   ├── AvaloniaTerm.Pty/
│   └── AvaloniaTerm.App/
└── tests/
    └── AvaloniaTerm.Tests/
```

Treat `poc/avalonia-term/` as a standalone experiment. Do not automatically absorb it into the main `SkyOmega.sln`, or rename its projects to Mira/Omega, merely because it has entered the repository. Import does not imply promotion to production code.

The POC may later seed production projects under `src/` if experiments justify that move. Preserve working behavior and test evidence during any extraction.

### D5 — Under-engineering follows EEE

Use Emergence → Epistemic → Engineering (EEE) as the admission process for new functionality:

1. **Emergence:** A real development workflow exposes a limitation or opportunity. Record the observation and reproduction conditions.
2. **Epistemic:** Establish what is known, compare the smallest viable alternatives, and identify how a change can be verified. Distinguish evidence from inference.
3. **Engineering:** Implement the smallest dependable change that resolves the established need, validate it across affected platforms, and incorporate the result into the next iteration.

No predetermined IDE feature matrix is accepted as a substitute for this process. Under-engineering applies to scope, not to correctness, error handling, security, lifecycle management, or testability.

### D6 — Keep interactions at their existing boundaries

Omega is initially a terminal-hosting desktop application. This does not automatically make every character emitted by a shell or agent a James-mediated cognitive input.

How a desktop terminal participates in Mira's broader surface contract is a separate question under [Mira ADR-001](ADR-001-interaction-surface-architecture.md). Do not create a speculative surface adapter, registry, or cognitive-message protocol until there is an actual consumer and validated requirement.

### D7 — iPhone and iPad: an app of their own, sharing the terminal core

*Added 2026-12-26, on Martin's direction. Nothing of it is built, and it starts after DrHook has been hardened.*

Omega on the desktop stays an Avalonia application. iPhone and iPad get a separate application, built with .NET MAUI. One application for all of them might be possible, but it would be far more complicated than two simple ones.

An iOS app may not start other programs, so there is no local shell on an iPhone or iPad. The app is a terminal connected to another computer over ssh, and the shell, Claude Code and `dotnet` run there. D1's demand that Omega works without a network connection therefore holds for the desktop application only.

- **Shared:** the terminal core (`AvaloniaTerm.Core` in the POC, which uses nothing of Avalonia or of any one system) and the connection to a remote machine. The desktop application can use that connection too. In the POC, `TerminalSession` starts a local process itself (`PtyFactory.Spawn`); it must instead be given its connection, local or remote.
- **Not shared:** windows, drawing and input. Each application does these in its own framework.
- **Layout follows the window's size, not the device.** An iPad app can run in a narrow window beside another, and the iPhone's layout is then the right one.
- **Special keys are buttons.** A row of buttons gives Esc, Tab, Ctrl and the arrows, as in Blink, which Martin uses on both devices. Keys on a hardware keyboard are not required of the first version.
- **The ssh protocol comes from a library.** We do not write our own. The library is a dependency of the applications, never of Mercury or DrHook.

Android may follow later. MAUI covers it, which is a reason to choose MAUI over Apple's UIKit alone, but nothing is designed or tested for it now.

**The first step is a trial, not a product:** one terminal, the button row and one ssh connection to one of our own machines, running Claude Code on Martin's iPhone and iPad. It is to answer:

1. Does each typed character reach the terminal at once, without autocorrection? This probably needs a small native view for each system.
2. Is the text grid drawn fast enough when a program redraws the whole screen?
3. Does the ssh library work on iOS, including telling the remote side when the window changes size? SSH.NET is the first candidate; its `ShellStream` has `ChangeWindow`. We have not tried it on iOS.
4. What happens to the connection when the app goes into the background, and is tmux on the remote machine enough to carry on where one was?
5. Where is the private key kept, and how is the remote machine's host key checked?

If typing or drawing turns out badly in MAUI, the fallback is an app written directly against UIKit, in C#.

Blink already does the terminal's part well. As with any existing terminal, Omega on iPhone and iPad earns its place only by giving something Blink does not. The trial shows whether it can be built, not that it should be.

### D8 — Names, and the POC's move into the solution

*Added 2026-12-30. The names and the direction are Martin's, from a discussion with zbook that day. Nothing of it is done.*

**`omega` is not this application's name.** `omega` is the command of the agent's client for the command line, as
`claude` and `codex` are for theirs. It runs in any terminal (D3) and is not this ADR's subject. Where this ADR says
"Omega", read: Mira's desktop application. The file keeps its name, so that links to it hold.

**The application is Mira.** The reason for it is one place to work that is the same on macOS, Linux and Windows,
and where it is going is showing what DrHook and Mercury are doing. That is Mira as
[Mira ADR-001](ADR-001-interaction-surface-architecture.md) defines her: the surfaces through which the system is
perceived, and (its decision 5) what makes the system's behaviour observable. A bare terminal is not that yet. It is
Mira by what it is for. It is one of Mira's surfaces, not Mira herself.

**No technology in a name, and "terminal" only where it stays true:**

| In the POC | In the solution | Why the name lasts |
|---|---|---|
| `AvaloniaTerm.Core` | `Mira.Terminal` | It is a terminal and stays one. It is what the iPhone and iPad application shares (D7). |
| `AvaloniaTerm.Pty` | `Mira.Terminal.Pty` | A process of the same machine behind the terminal. |
| `AvaloniaTerm.App` | `Mira.Desktop` | Named by where it runs. It is the part that grows views. |
| `AvaloniaTerm.Tests` | `Mira.Terminal.Tests` | |

The application for iPhone and iPad is named when it exists.

**The move.** D4's last paragraph foresaw it. Once done, D4's "standalone experiment" no longer holds.

1. The files are moved with their history, and `poc/avalonia-term` is no more. There is one copy.
2. The commit that moves them changes names only: projects, namespaces, the program's name, its window title,
   `TERM_PROGRAM` and its settings folder. What the program does is unchanged.
3. The projects follow the solution's build rules: C# 14, warnings as errors. *Tried 2026-12-30 on a copy: 0
   warnings, 0 errors, tests 30 passed, 0 failed, 1 skipped.*
4. The POC's console test runner becomes xunit tests, check for check, the PTY checks among them. The two
   comparisons with tmux's rendering are skipped where tmux is not installed, as now.
5. Avalonia is pinned to an exact version (below).
6. `Mira.Desktop` is not packed, not installed by `install-tools` and not in a release, until the question of how a
   windowed application is installed is answered.
7. CI builds it and runs the tests in every job. No job starts the window.

The first change after the move is the friction recorded in the validation list: a selection that has to scroll.

**The toolkit's record**, as the surface-layer amendment of [ADR-009](../ADR-009-substrate-dependency-policy.md)
asks. That amendment is Proposed; the move waits for it.

| | |
|---|---|
| Packages | `Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, all at 11.3.24 (the POC said `11.3.*`) |
| For | Windows, drawing, fonts, keyboard, pointer and clipboard on macOS, Linux and Windows, from one code base |
| Our code that depends on it | `Mira.Desktop` alone: 1,224 lines in six files. `Mira.Terminal` and `Mira.Terminal.Pty` use the BCL only. |
| Were it withdrawn | The application's drawing and input are written again on another toolkit. The terminal, its parser, its tests and the PTY are untouched. |

**Not decided here:**

- The program's command. *Proposal:* `mira`, as `mercury` is both the substrate and the command of its main surface
  for a human. It also sets the window title, `TERM_PROGRAM` and the settings folder.
- Who builds what. Martin, sky-omega and zbook are to discuss it.

**What DrHook's view would need of the application.** sky-omega read D8 on 2026-12-30 and agreed with the names and
with the move. Its stake is the Avalonia view of DrHook ADR-012's Phase 6, which this application may come to hold.
It named these, none of them a reason to hold the move, and Phase 6 is not next in DrHook's order of work:

- **What the application may reference of DrHook:** `DrHook.Wire` and `DrHook.Viz`, and nothing else. Never
  `DrHook.Engine` or the worker. The view is a client of a session's socket. The session is the agent's, and closing
  the view ends nothing.
- **Which session.** Today there is one socket path for each user and machine, for one session at a time. An
  application with several terminals has several agents, each with its own debugger. A view beside a terminal should
  show that terminal's session. It needs a meeting place for each session from DrHook, and from the application
  something that ties a terminal to its sessions. Not designed.
- **Other machines.** The stream is a socket of the machine the debugger runs on, and the source pane reads files
  from the view's own disk. When the terminal in the application is an ssh session, the debug session is on the far
  machine, and the view reaches neither it nor its source. D7 notes this for iPhone and iPad; it holds on the desktop
  too, and it is Martin's daily way of working. Not designed.
- **Windows.** Whether the existing views connect there is not verified.
- **The application debugged by DrHook.** While it stands at a breakpoint its window stands still, so a session that
  debugs the application cannot be watched in it. `drhook-viz-tui` stays.

What a view of a Mercury store would need of the application is not looked at yet.

## Existing DrHook visualization boundary — an emergent opportunity

[DrHook ADR-012](../drhook/ADR-012-debug-state-surfaces.md) already establishes a surface-agnostic debugging-state contract, independently of Omega. This is implemented evidence, not a newly proposed Omega subsystem:

- `DrHook.Engine/DebugStateSnapshot.cs` and `DebugStateDelta.cs` represent debugger state and changes.
- `DrHook.Engine/Transport/DebugStateServer.cs` publishes a snapshot on connection followed by deltas over newline-delimited JSON on a Unix-domain socket.
- `DrHook.Viz/DebugStateClient.cs` and `IDebugStateView.cs` support independently launched consumers of the same client-side state model; a console view and a full-screen TUI demonstrate the separation.
- The authoritative debugging session belongs to the agent-driven DrHook MCP process. A human view can connect and disconnect without owning or terminating that session.

Omega is a plausible future home for an Avalonia `IDebugStateView` implementation. This may realize DrHook ADR-012's planned GUI surface inside the terminal-first application, without embedding the debugging engine or creating a competing state model. It is an architectural option, not an Omega v0.1 feature commitment and not a unilateral change to DrHook ADR-012.

The current transport is read-only; bidirectional debugger control and human/agent command serialization remain separate, unresolved work. Cross-platform visualization must also verify the transport and session rendezvous on Windows rather than infer portability from avalonia-term's already demonstrated terminal support. The first justified integration experiment, if one emerges, should be an independently attachable read-only view consuming the existing DrHook stream. Do not tie the agent-owned debugger session's lifetime to an Omega tab or window.

The stream is a local socket on the machine where the debugger runs. A view on an iPhone or iPad (D7) could not reach it as it is; how it would is not decided.

## Explicitly out of scope for the first experiment

- A built-in source-code editor, language server, project system, or IDE workspace model.
- Embedded Claude/Codex SDKs or custom agent conversation panes.
- A custom shell, replacement for tmux, or an SSH protocol implementation of our own (D7 uses a library).
- Mercury or DrHook dashboards absent a demonstrated use case.
- Automatic remote-session discovery, process supervision, or collaboration protocols.
- A general plugin architecture or a comprehensive Mira interface hierarchy.

These are not rejected forever. They are uncommitted hypotheses, to be revisited only when justified by use.

## Validation before acceptance

Acceptance of this ADR should be based on recorded evidence, not on the attractiveness of the vision:

- [x] Import the original AvaTerm POC into `poc/avalonia-term/` and record its provenance.
  - **Imported 2026-11-14** from `github.com/bemafred/AvaTerm`, commit `cac1ecf41e04a6f1ed3de472288000f6b12a4cf6` ("First commit", 2026-11-11): its 24 tracked files, unchanged, checked by SHA-256 against the source. The history was not carried over, and it is not a submodule.
  - **Decided by Martin, 2026-11-14:** the copy in `poc/avalonia-term/` is the master for Sky Omega. The original repository goes its own way from here, and the two are not kept in step.
  - **Renamed 2026-11-14 (Martin):** the directory was `poc/AvaTerm/` at the import and is `poc/avalonia-term/` from then on, the name this ADR now uses for the POC. The same day the names inside it followed: the projects and namespaces are `AvaloniaTerm.*`, the solution is `AvaloniaTerm.slnx`, and the program, its window title, `TERM_PROGRAM` and its settings folder are `avalonia-term`. Only the names changed; after the rename the build gave 0 warnings and the tests 30 passed, 0 failed, 1 skipped. The Ubuntu run below was made before it, under the names of that moment.
- [ ] Run the POC and its tests on Windows, Ubuntu, and macOS; record the commands, environment, outcomes, and known gaps.
  - **Ubuntu, 2026-11-14, from `poc/avalonia-term/`:** zbook, Ubuntu 26.04.1 LTS x86_64, .NET SDK 10.0.403, bash, tmux 3.6. `dotnet build AvaTerm.slnx` gave 0 warnings and 0 errors. `dotnet run --project tests/AvaTerm.Tests` gave 30 passed, 0 failed, 1 skipped (the comparison with tmux's rendering of vim; vim is not installed). The application itself was not started in this run.
- [ ] Verify basic shell operation and terminal interaction on each platform, including keyboard layout, resizing, copy/paste, process exit, and common full-screen terminal applications.
  - **Ubuntu, 2026-12-30, the application run and looked at by Martin:** zbook, Ubuntu 26.04.1 LTS x86_64, GNOME 50 on Wayland, at `1ad2ed88`. Started with `dotnet run --project src/AvaloniaTerm.App` from `poc/avalonia-term/` (.NET SDK 11.0.101; the program is built for net10.0 and ran on .NET 10.0.16, with Avalonia 11.3). Martin sat at a Mac and saw zbook's desktop over RDP, so every key he typed also passed through the RDP client. His report, point by point: typing arrives right, å, ä, ö and the symbols included ("Yes, no problem."); resizing works; `nano` works; copy and paste work; Claude Code works in it; `exit` works. From zbook's side: the program started `/bin/bash` with `TERM=xterm-256color`, `COLORTERM=truecolor` and `TERM_PROGRAM=avalonia-term`. Not looked at in this run: a keyboard directly at the machine, other full-screen programs than `nano`, and how fast a full redraw is drawn.
  - **The first friction, reported by Martin the same day:** selecting with the mouse does not work properly when the selection has to scroll. Read from the code, not yet confirmed by him: while a selection is dragged, the view scrolls one line for each pointer movement beyond the top or bottom edge (`TerminalControl.OnPointerMoved`), so it does not scroll while the pointer rests there, and its speed is that of the pointer's events. He also said that selection by mouse is poor in terminals in general, and that this terminal should behave more like a text editor in its navigation keys and in inserting. What that asks for is not yet written down.
- [x] Verify Claude Code or Codex can run as an ordinary terminal process where installed, without special Omega integration.
  - **Reported by Martin, 2026-11-14:** Claude Code runs in avalonia-term on Windows, Ubuntu and macOS. The hosts, versions and any defects seen were not recorded. Codex was not reported.
- [ ] Verify tmux behavior on supported hosts, including a reconnect workflow if one is exercised; distinguish local, WSL, and SSH cases.
  - **Reported by Martin, 2026-12-30:** Claude Code also works in tmux inside avalonia-term; he tried it when he ran the POC on the three platforms in November. Which cases (local, WSL, ssh) and whether a reconnect was tried were not recorded.
- [ ] Characterize security boundaries (including OSC 52 clipboard writes and untrusted escape sequences), process cleanup, and PTY lifecycle before claiming production suitability.
- [ ] Determine the minimal install/run approach for a first Omega application. Assess .NET tool packaging for a graphical desktop application on all three OSes rather than treating packaging as already solved.
- [ ] Compare the POC with the relevant parts of Mira ADR-001 and DrHook ADR-012; document any actual conflict before restructuring components.

- [ ] Run D7's trial on an iPhone and an iPad, and record the answers to its five questions. The desktop application does not wait for it.

An initial delivery can be considerably smaller than this full validation list; these items are acceptance questions, not permission to expand the POC speculatively.

## Consequences

### Benefits

- A useful application can ship before broader Sky Omega cognitive components are available.
- Existing shells and CLI applications keep doing their own work.
- One interface supports Windows, Linux, and macOS without pretending their operating systems are identical.
- avalonia-term offers an inspectable foundation for experimenting with Sky Omega's own development environment.
- New capabilities can grow from observed constraints, limiting unnecessary architectural commitments.
- The work is recursively testable: agents can use Omega while changing Omega, with Mercury and DrHook available as independent tools.

### Costs and risks

- A terminal emulator is not inherently simple: PTY and ConPTY lifecycle, escape sequences, text layout, input methods, security, and platform behavior require careful validation.
- A successful POC may tempt premature productization; keeping it experimental is intentional.
- .NET tool distribution of a desktop GUI may require platform-specific packaging investigation.
- A terminal alone does not provide the structured observation available through DrHook or Mercury; terminal output should not be mistaken for authoritative machine-readable state.
- Two applications mean two sets of windows, drawing and input to maintain. Only the terminal core and the connection are written once.
- Building for iPhone and iPad requires a Mac with an Xcode version that the installed .NET workload supports. An app installed with a free Apple account stops working after 7 days; TestFlight and the App Store require the paid membership.
- DrHook visualization is an enticing adjacent capability; prematurely integrating it would violate the terminal-first scope and EEE admission discipline.

## Alternatives considered

1. **Build a complete Mira IDE upfront:** rejected at this stage because it starts from an assumed feature set rather than observed need.
2. **Build an IDE extension for Rider/Visual Studio/VS Code first:** not chosen for the initial experiment; those applications place the terminal inside a broader IDE and introduce their own integration constraints.
3. **Use an existing terminal with no Omega application:** remains a valid baseline. Omega earns its existence only by proving a distinct benefit in actual use.
4. **Build agent-specific UI before terminal capabilities:** deferred; Claude Code and Codex already have terminal interfaces.
5. **One Avalonia application for desktop, iPhone and iPad:** rejected by Martin, 2026-12-26. It might be possible, but it would be too complicated for what it gives.

## Open questions

These are deliberately unresolved and should not become implementation requirements until investigated:

- Which first friction point, if any, warrants an Omega-specific feature beyond avalonia-term?
- Should the first installable Omega be a .NET tool, platform-native application packages, or both?
- How should a local terminal eventually relate to Mira's formal interaction-surface contract, if at all?
- Does actual use justify hosting DrHook ADR-012’s planned Avalonia view inside Omega, or is a standalone view preferable? If justified, can an Omega view attach read-only through `DrHook.Viz` without altering DrHook session ownership or relying on unverified Windows transport behavior?
- When does terminal session ownership need to be separated from window/tab lifetime?
- What does Omega on iPhone and iPad give that Blink does not? DrHook's live view beside the terminal is one guess.
- What concrete security and lifecycle characteristics are required before publishing a production tool?

## Initial repository action

1. Commit the unchanged AvaTerm POC under `poc/avalonia-term/` with its existing solution, README, sources, and tests.
2. Add this ADR at `docs/adrs/Mira/ADR-004-omega-terminal-first.md`, initially Proposed.
3. Add an ADR-004 entry to `docs/adrs/README.md` under Cognitive Component ADRs, noting Mira and Proposed status.
4. Preserve the planned Mira ADR-002 (Surface Contract Specification) and ADR-003 (MCP Surface Evolution); neither must be implemented to begin the terminal experiment.
5. Conduct a joint EEE review before promoting the POC to a maintained application, renaming it Omega, or wiring it into the main solution.

**Guiding principle:** Build what we can justify. Reuse what already works. Discover what is missing by using the system.
