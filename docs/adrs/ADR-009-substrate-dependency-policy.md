# ADR-009: Substrate Dependency Policy — Four-Axis Admission Rule

**Status:** Accepted — 2026-05-19 (clarified 2026-05-21 — native runtime-substrate assets, see Clarification section; amended 2026-10-30 — TraceEvent and Roslyn admitted, see Admissions recorded 2026-10-30; amended 2026-12-29 — the host layer, see Amendment (2026-12-29))

## Context

Sky Omega's three substrates — Mercury (knowledge), Minerva (thought), DrHook (runtime observation) — have followed an informal "BCL only" rule: no NuGet references in substrate `.csproj` files. Mercury and Minerva implement this strictly. DrHook v1 does not — it references `Microsoft.Diagnostics.NETCore.Client`, which has sat as a latent anomaly since the substrate was integrated into sky-omega on 2026-04-06.

The intuition behind "BCL only" was substrate independence — avoid external version evolution, deprecation, and naming churn we don't control. But "BCL only" interpreted as `System.*` literally turns out to be too brittle a line. Three reasons surfaced in the 2026-05-18 / 2026-05-19 review:

1. **`System.*` itself isn't an absolute stability guarantee.** Parts of `System.Web.Mail`, `System.AppDomain`, `System.Remoting`, and `System.Configuration` have been deprecated, moved, or had API breakage across .NET versions. BCL is a strong line, not an immovable one.

2. **The "trust nothing" reductio.** Pure substrate independence would mean writing our own .NET runtime. We don't, and we shouldn't. Sky Omega rests on .NET as a substrate of its own — the question isn't whether to depend on Microsoft, but where the substrate-relevant boundary lies inside that dependency.

3. **Same-vendor doesn't mean same-stability — but it also doesn't mean same-risk-as-third-party.** `Microsoft.Diagnostics.NETCore.Client` (owned by the `dotnet/diagnostics` team, runtime-adjacent, versioned in lockstep with .NET releases, wire-protocol versioned via `DOTNET_IPC_V1` magic) is qualitatively different from netcoredbg (Samsung, separate cadence, no protocol stability mechanism). Treating both as equally "excluded" produces engineering effort that doesn't actually improve substrate independence.

The discipline question this ADR settles: **what is the rule for deciding whether a NuGet can be admitted to a substrate?**

## Scope

This policy applies to:

- **Substrate code** — Mercury, Minerva, DrHook (current substrates; future substrates by extension).
- **Cognitive component code** — Lucy, James, Mira, Sky. The substrate-independence value carries forward into the components built on substrates.

Out of scope (permissive policies apply):

- **Test projects** (`*.Tests/`) — may use xUnit, FluentAssertions, and similar test-frame NuGets.
- **Benchmark projects** (`benchmarks/`) — BenchmarkDotNet is admitted by convention.
- **Examples** (`examples/`) — illustrative code, not substrate.
- **Tools and dev infrastructure** (`tools/`, `scripts/`) — operational tooling, separate from substrate sovereignty.

The reason for the substrate / cognitive-component scope is that those components are what Sky Omega *ships*. Dev-time infrastructure can use whatever serves the discipline of building and validating the shipping substrate.

## Clarification (2026-05-21): native runtime-substrate assets are not managed dependencies

The four-axis test governs **managed NuGet dependencies** — packages whose managed API surface the substrate binds to, carrying their own versioning, naming, and package semantics. It does **not** govern **native runtime-substrate assets**: the .NET runtime's own native components (`libcoreclr`, `libdbgshim`, `libmscordbi`, the apphost), the operating system, and the hardware. These are the platform Sky Omega *executes on*, reached via P/Invoke — the same category as Minerva's direct hardware access. They are depended-upon the way the OS kernel and the CPU are: not "admitted" through any test, because there is no alternative and no meaningful "walk away." They are below the dependency line — they are the substrate itself.

**Surfaced by DrHook.Engine probe 02 (2026-05-21).** `dbgshim` — the native shim that bridges to `ICorDebug` — is absent from the .NET runtime install for .NET 7+; it moved to `dotnet/diagnostics` and now ships via the `Microsoft.Diagnostics.DbgShim[.<rid>]` NuGet. But that NuGet is a **redistribution vehicle for a native binary** (`runtimes/<rid>/native/libdbgshim.dylib`), not a managed API the substrate references. The engine `dlopen`s / P/Invokes `libdbgshim`; it binds to no managed surface. dbgshim is therefore part of the .NET debugging substrate — the same category as `libcoreclr` — and is relied upon as platform, not admitted via the four axes. As put during the 2026-05-21 review: *we have no choice but to rely on it; it must be viewed as very much a part of .NET itself.*

**Why axis 4 (replaceability) does not apply.** Replaceability tests whether a *dependency* can hold us hostage. A runtime-substrate asset cannot be meaningfully reimplemented — you cannot rewrite `libcoreclr`, the kernel, or the debugging shim — and that impossibility is exactly what marks it as platform rather than dependency. Substrate independence was never about avoiding the platform (that would mean writing our own runtime — the Context #2 reductio); it was about avoiding application-framework dependencies with their own semantics.

**The distinction in one line:** bind to a *managed API* → it faces the four axes; P/Invoke a *native binary that is part of the runtime / OS / hardware* → it is platform substrate and faces none.

## Decision

Sky Omega substrates and cognitive components use `System.*` and platform P/Invoke by default. **A NuGet may be admitted only if it satisfies all four of the following axes.** Each admission is decided per-NuGet and recorded in an ADR — this one for the inaugural admission, or a successor ADR for future admissions. Default is exclusion. Admission requires explicit justification on every axis.

### Axis 1 — Origin

The NuGet must be **Microsoft-owned, by the .NET runtime team or a directly adjacent infrastructure team.** Concrete admissible origins:

- `dotnet/runtime` — the runtime, BCL, base libraries
- `dotnet/diagnostics` — diagnostic IPC, EventPipe tooling, dump generation
- `dotnet/symstore` — symbol store and source-link infrastructure
- `dotnet/command-line-api` — runtime-adjacent argv infrastructure (when stable)

Concrete excluded origins:

- Application-stack teams: `aspnetcore`, `efcore`, `machinelearning`, `extensions` (`Microsoft.Extensions.*`)
- Azure / Power Platform / Office teams
- Third-party teams regardless of license — Samsung's netcoredbg, JetBrains, etc.

**Rationale:** runtime-team ownership means the package's evolution is tied to runtime evolution. Application-stack teams pivot independently of runtime cadence; same vendor does not imply same release lifecycle.

### Axis 2 — Shape

The NuGet must **extend a runtime or platform primitive** that BCL doesn't surface — "lets you reach a capability you can't get from `System.*` alone." It must **not impose a design pattern**, opinion, or framework.

Extending (admissible):

- Access to a runtime-level protocol — diagnostic IPC, EventPipe NetTrace, perf counters
- Access to a kernel-level capability — kernel events, eBPF, ETW
- Access to a platform primitive — Windows registry, mach kernel APIs not covered by `System.*`

Imposing (excluded):

- DI containers, IoC frameworks (e.g., `Microsoft.Extensions.DependencyInjection`)
- Logging abstractions and provider patterns (e.g., `Microsoft.Extensions.Logging`)
- Configuration frameworks (e.g., `Microsoft.Extensions.Configuration`)
- Object-relational mappers, query builders (e.g., `EntityFrameworkCore`)
- Web frameworks, middleware, hosting models (e.g., `AspNetCore`)
- Serialization with opinion (most JSON converters that bind to a worldview)

**Rationale:** extending primitives doesn't bind us to a design philosophy. Imposing patterns does. Substrate code that imports `Microsoft.Extensions.DependencyInjection` inherits a specific philosophy of dependency injection that becomes part of the substrate's identity. Substrate code that imports `Microsoft.Diagnostics.NETCore.Client` inherits no philosophy — it gets access to a wire protocol it could not otherwise reach.

### Axis 3 — Stability mechanism

The dependency must have **explicit versioning in the dependency itself**, not just vendor reputation:

- Wire-protocol versioning (e.g., `DOTNET_IPC_V1` magic string; intended `V2` if breaking changes occur)
- Documented semantic versioning on public types
- Documented deprecation path with announced support windows

**Rationale:** vendor reputation is necessary but not sufficient. A package with a wire-protocol version field can be reasoned about across versions; a package whose stability is "Microsoft probably won't break it" is a hope, not a contract. Sky Omega substrates are built to outlast individual .NET releases — they need the contractual mechanism, not the hope.

### Axis 4 — Replaceability

The dependency must be **reimplementable from public spec in bounded effort.** Our use of the dependency is a simplification choice for v1, not a long-term moat.

Test: if Microsoft deprecated or abandoned the package tomorrow, could we reimplement equivalent functionality from publicly-available specs in **2–6 weeks** of focused work? If yes, the dependency is a v1 simplification we can walk back. If no, we are locked in and the admission is rejected.

**Rationale:** substrate independence is the destination; v1 admission is the staging. The "could rewrite it" option is what preserves the substrate from being held hostage to vendor decisions, even when we choose not to exercise the option. A dependency that fails this axis is structurally captured; a dependency that passes it is voluntarily simplified.

### Admission record format

Each admission ADR (this one or a successor) includes a four-axis evaluation table:

```markdown
## Substrate dependency admission: <PackageName>

| Axis | Justification |
|---|---|
| 1. Origin | <org/team owner of the NuGet> |
| 2. Shape | <"extends X primitive" — required form> |
| 3. Stability | <protocol or semver mechanism, cite documentation> |
| 4. Replaceability | <effort estimate to reimplement from spec> |

**Admitted under:** ADR-009 substrate dependency policy.
**Substrate(s) using:** <list>.
**v1 vs destination:** <"keep" or "v1 simplification, native in v2 driven by X">.
```

This record lives in the ADR that admits the dependency — either inline (this ADR for the inaugural admission) or in a successor ADR's body.

## Consequences

### Immediate admission: `Microsoft.Diagnostics.NETCore.Client`

| Axis | Justification |
|---|---|
| 1. Origin | `dotnet/diagnostics`, runtime-team-adjacent. Versioned in lockstep with .NET releases. |
| 2. Shape | **Extends** — provides client access to the Diagnostic IPC protocol and EventPipe NetTrace format that aren't reachable from `System.*` alone. Does not impose a debugger or observability pattern; the substrate (DrHook.Engine) decides what to do with the wire-level access. |
| 3. Stability | Wire protocol versioned via `DOTNET_IPC_V1` magic (V2 would change the magic, return `DS_IPC_E_UNKNOWN_MAGIC`). C# public surface semver-versioned. Both mechanisms documented in `dotnet/diagnostics/documentation/design-docs/ipc-protocol.md`. |
| 4. Replaceability | Reimplementable from the public IPC protocol spec in ~1–2 weeks for Layer 1 (Diagnostic IPC client) and Layer 2 (EventPipe NetTrace parser) combined. Survey at `poc/drhook-engine/findings/01-ipc-protocol-survey.md` confirms the spec is sufficient. |

**Admitted under:** this ADR.
**Substrate(s) using:** DrHook.Engine (planned; current DrHook v1 already uses it informally — this admission canonizes it).
**v1 vs destination:** **keep.** The dependency satisfies all four axes; substrate independence is not improved by reimplementing it. If a substrate-driven reason surfaces later (version drift, an unhandled quirk, vendor deprecation, or a substrate-correctness investigation that requires owning the protocol decoder), the public spec makes the rewrite tractable on the timeline established under axis 4.

### Admissions recorded 2026-10-30: TraceEvent and Roslyn

DrHook references two more managed NuGets: TraceEvent since its first commit (`992e7be`, 1.5.0, 2026-03-23), and
Roslyn in DrHook.Engine since 2026-05-28 (`5dd2a6a`). DrHook.Engine's project file cites this ADR for both, but
neither had an admission record. The downstream section below also credits the EventPipe parser
(`EventPipeEventSource`) to `Microsoft.Diagnostics.NETCore.Client`; that class is in TraceEvent. Martin admitted both
on 2026-10-30. Neither owner is named in Axis 1's examples, so each record says why it is runtime-adjacent.

#### Substrate dependency admission: `Microsoft.Diagnostics.Tracing.TraceEvent`

| Axis | Justification |
|---|---|
| 1. Origin | Microsoft, published from [`microsoft/perfview`](https://github.com/microsoft/perfview) by the .NET performance and diagnostics engineers. It is the reference reader for the runtime's own trace formats: `dotnet-trace` in `dotnet/diagnostics` references it directly. |
| 2. Shape | **Extends** — parses the EventPipe NetTrace stream that `NETCore.Client`'s `EventPipeSession` delivers into typed runtime events (`EventPipeEventSource`; the CLR, sample-profiler and dynamic parsers). It imposes no observability pattern: DrHook's `StackInspector` subscribes to the events it summarizes and decides what they mean. |
| 3. Stability | The NetTrace format carries its version in the file: a `Nettrace` magic followed by major and minor version numbers. Its specification, [`NetTraceFormat.md`](https://github.com/microsoft/perfview/blob/main/src/TraceEvent/EventPipe/NetTraceFormat.md) (version 6, with version 5 kept), states the rules: a reader stops at a major version it does not know and continues across minor versions, skipping blocks it does not recognize. The package is semver-versioned on NuGet. |
| 4. Replaceability | Reimplementable from that specification. The NETCore.Client record above estimates the IPC client and the NetTrace parser together at ~1–2 weeks; DrHook reads only exception, GC, contention and sample-profiler events from it. |

**Admitted under:** this ADR, 2026-10-30.
**Substrate(s) using:** DrHook.Engine (`Diagnostics/StackInspector`, behind `drhook_snapshot`).
**v1 vs destination:** **keep**, on the same terms as `NETCore.Client`: rewrite only if a substrate-driven reason surfaces.

#### Substrate dependency admission: `Microsoft.CodeAnalysis.CSharp` (Roslyn)

| Axis | Justification |
|---|---|
| 1. Origin | Microsoft, [`dotnet/roslyn`](https://github.com/dotnet/roslyn): the C# compiler of the .NET platform, released with the SDK. The project file's reason, "Roslyn IS the platform compiler chain", is this axis. It is not the native-substrate clarification above: DrHook binds to Roslyn's managed API, so it faces the four axes. |
| 2. Shape | **Extends** — gives access to C#'s own grammar. DrHook parses a breakpoint condition or a log-message template into a syntax tree and walks it into a typed `Expression.Compile()` delegate (`Expressions/CSharpCondition`, finding 34). Nothing is compiled by Roslyn and no compiler pipeline is imposed: DrHook uses the parser and the syntax types, nothing else. |
| 3. Stability | Roslyn tracks its public API in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` files checked by analyzers, so a public change is a reviewed diff; the package is semver-versioned with the compiler. |
| 4. Replaceability | Bounded by the subset DrHook reads: literals, names, member access, parentheses, unary `-` and `!`, arithmetic, comparisons, `&&` and `||`, and interpolated strings. A hand-written parser for that subset, by C#'s published grammar, is days of work, inside the 2–6 week bound. A full C# parser is not, and is not needed. |

**Admitted under:** this ADR, 2026-10-30.
**Substrate(s) using:** DrHook.Engine (`Expressions/CSharpCondition`: `drhook_break_source` and `drhook_break_function` conditions, logpoint templates).
**v1 vs destination:** **keep** while the subset grows with the debugger's needs. If expression evaluation stays this small, a native parser of the subset is a reasonable later simplification.

### Immediate exclusion: netcoredbg (codifies existing state)

| Axis | Justification |
|---|---|
| 1. Origin | Samsung, MIT-licensed, separate maintenance cadence from .NET runtime. Fails. |
| 2. Shape | Imposes a DAP-server-plus-ICorDebug-consumer architecture. Fails. |
| 3. Stability | Loose semver on its own surface; the underlying ICorDebug surface it consumes has no explicit stability mechanism beyond Microsoft's general COM-ABI promises (which are about the *interface*, not netcoredbg's use of it). macOS/ARM64 maintenance dormant since 2023 — empirical evidence that the stability mechanism is insufficient. Fails. |
| 4. Replaceability | The replacement *is* native ICorDebug interop — substantial work, but the only path that produces a substrate-grade runtime-inspection layer. Passes the replaceability axis; fails because three preceding axes already exclude it. |

**Conclusion:** netcoredbg remains excluded. The DrHook.Engine substrate work concentrates on native ICorDebug interop — Layer 3 of the original PoC design. That's the layer where substrate independence actually matters.

### Downstream effects

**DrHook.Engine scope narrows.** ADR-006 (DrHook engine) will be amended to reflect:

- **Layer 1 (Diagnostic IPC client):** use `Microsoft.Diagnostics.NETCore.Client` as substrate-admitted dependency. No native reimplementation under v1.
- **Layer 2 (EventPipe NetTrace parser):** same — use the NuGet's `EventPipeSession` / `EventPipeEventSource` surface.
- **Layer 3 (ICorDebug native interop):** the substrate work. BCL-only with P/Invoke, replaces netcoredbg, is where the substrate-independence claim is paid for.

Engine v1 scope reduction: an estimated 60–70% of the originally-planned protocol-replacement work moves from "substrate engineering" to "substrate-admitted dependency."

**`poc/drhook-engine/` scope narrows** to Layer 3 emergence. The IPC protocol survey at `findings/01-ipc-protocol-survey.md` is retained as **characterization of the admitted dependency's protocol**, not as implementation prep. Probe 01 (BCL-only Diagnostic IPC round-trip) is no longer load-bearing; the equivalent operation is `DiagnosticsClient.GetProcessInfo()`.

**Mercury and Minerva are unaffected.** Their substrates have zero NuGets because no candidate has cleared the four axes for them — not because of the strict-BCL line. The policy is permissive, not prescriptive. Each substrate decides per-candidate; neither Mercury nor Minerva has surfaced one warranting admission.

### Forward effects

The policy enables future cases without re-litigating the framing:

- If `System.CommandLine` reaches GA, it can be admitted to substrates that benefit from richer argv parsing — passes axis 1 (`dotnet/command-line-api`, runtime-adjacent), axis 2 (extends), axis 3 (semver), axis 4 (parsing is well-understood).
- If a Windows-port substrate needs registry access, `Microsoft.Win32.Registry` is admittable — axes 1–3 trivial; axis 4 trivial (registry via P/Invoke is ~100 lines).
- `Microsoft.Extensions.DependencyInjection` remains excluded. Substrates that need composition do it manually or via custom factories. The cost of writing that is the price of not inheriting a DI philosophy into the substrate identity.

### What this policy does NOT change

- **Mercury and Minerva's existing zero-NuGet stance.** They have it because no candidate has cleared the four axes for them. The policy isn't a license to add NuGets — it's a discipline for deciding.
- **The destination.** Substrate independence remains the long-term value. The policy admits dependencies *that don't compromise it* under the four-axis test. A package that passes does not compromise the property; the substrate could walk away from it in bounded effort.
- **The ADR-back-reference requirement.** Every admission ties to an ADR that documents the axis evaluation. Admissions cannot slip in via build-time NuGet adds without a paper trail.
- **The DrHook v1 → DrHook.Engine transition.** DrHook v1's continued use of the NuGet is no longer an "anomaly to fix" but a **substrate-admitted dependency.** The actual driver of the engine rewrite — replacing netcoredbg with native ICorDebug — remains.

## Amendment (2026-12-29): the host layer

**Accepted by Martin on 2026-12-29** ("I accept the amendment"), and in force. Drafted by zbook the same day, on
Martin's word, after his question whether the BCL-only rule is as strict as we had read it. It writes down a
convention that has been followed since 2026-02-07 and that no ADR stated as a rule.

### What is

The tools at the top carry packages that the four axes exclude by name (`Microsoft.Extensions.*`, "hosting models"),
and none has an admission record:

| Project | Package | Brought in by |
|---|---|---|
| Mercury.Mcp | `ModelContextProtocol`, `Microsoft.Extensions.Hosting` | Mercury [ADR-019](mercury/ADR-019-global-tool-packaging.md), 2026-02-07: "Mercury core library remains BCL-only; only the MCP host adds dependencies" |
| DrHook.Mcp | `ModelContextProtocol`, `Microsoft.Extensions.Hosting` | DrHook [ADR-003](drhook/ADR-003-mcp-sdk-adoption.md); [ADR-004](ADR-004-drhook-runtime-observation-substrate.md): "Host-layer deps (per convention)" |
| Mercury.Hosting | `Microsoft.Extensions.Hosting` | Mercury [ADR-065](mercury/ADR-065-mercuryd.md), 2026-11-20: "Packages from outside the BCL come in at the top only" |
| Mercury.Daemon | `Microsoft.Extensions.Hosting.WindowsServices`, `Microsoft.Extensions.Hosting.Systemd` | Mercury ADR-065 |

Read strictly, this ADR's scope ("what Sky Omega ships") covers them, and they fail Axis 1 and Axis 2. Read as it
has been followed, the four axes are the substrates' rule. Mercury's
[ADR-070](mercury/ADR-070-mercurys-own-http-server.md) read it strictly, and so did not weigh ASP.NET Core for
mercuryd.

### The rule

- **The host layer** is a project that is a process's entry, or a library that only such projects use:
  Mercury.Mcp, Mercury.Daemon, Mercury.Hosting, DrHook.Mcp. Mercury.Cli is at the top too, and takes nothing.
- **The four axes stay the rule below it:** for the substrates, the libraries over them, and the cognitive
  components.
- **The host layer may take:**
  - what Microsoft ships with .NET itself, in the same release and under the same support: the
    `Microsoft.Extensions.*` libraries, and the ASP.NET Core framework;
  - the SDK of a protocol the host speaks (today the MCP SDK).
- **Each is recorded** in the ADR that brings it in: what it is for, and what we would do were it withdrawn.
- **Nothing of it reaches down:**
  - no type of a host-layer package appears in a substrate's API (Mercury ADR-021 said it for the MCP SDK);
  - no substrate project references a host-layer project.
- **Anything else in the host layer** (a third party's package, another Microsoft team's) faces the four axes.

### What it does not change

- The substrates' rule, and Mercury's and Minerva's zero packages.
- "If it is worth depending on, it is worth understanding deeply enough to implement" (`CONTRIBUTING.md`), which is
  said of Mercury and Minerva.
- DrHook.Engine's admissions above.

## Amendment (2026-12-30): the surface layer

**Proposed on 2026-12-30. Not in force until Martin accepts it.** The principle is Martin's, stated that day; zbook
wrote it down, and sky-omega read it. It came up when Martin proposed to move the terminal proof of concept,
`poc/avalonia-term`, into the solution as Mira code ([Mira ADR-004](Mira/ADR-004-omega-terminal-first.md) D8).

### What is

- This ADR's scope names Mira. Yesterday's amendment says that a third party's package in the host layer "faces the
  four axes".
- Avalonia does not pass them. It is a third party's (Axis 1). It is a user interface framework, with its own model of
  controls, styling and an application's life (Axis 2). A toolkit that draws windows, text and input on three systems
  is not rewritten from a public specification in two to six weeks (Axis 4). .NET MAUI, named for iPhone and iPad in
  Mira ADR-004 D7, is Microsoft's but an application team's, and fails the same three.
- Yet Avalonia is decided. DrHook [ADR-012](drhook/ADR-012-debug-state-surfaces.md), 2026-06: "The views are
  application-layer surfaces and may use view frameworks: Avalonia for the GUI is settled (Martin)." The reason for
  it is one experience over macOS, Linux and Windows.
- It has not met this policy before, because nothing with a window was in the solution. The proof of concept has its
  own build rules under `poc/`, and the Avalonia programs beside it are targets for DrHook's tests.

So two decisions disagree in writing, and nothing says how a graphical surface may be built.

### The principle

Sky Omega builds substrates, and a few things that rely on them.

- **Sovereignty belongs to the substrate level.** That is storage and query, inference and runtime observation
  (Mercury, Minerva, DrHook), and it is cognition: Lucy, James and Sky, which are what make the parts one system.
  What others build on must not itself be held by a third party. The chain of dependencies stops here: every
  package is a supply chain, a supply chain is a security risk, and where it is in our power to have none, we have
  none. There the four axes are the rule.
- **.NET makes the operating systems one platform, up to the user interface.** Below it, the same code runs on
  macOS, Linux and Windows. At the user interface the systems part ways: each desktop system draws in its own way,
  Linux distributions differ among themselves, and iPhone and iPad differ from all of them. This difference is what
  separates one interaction surface from another. .NET does not close it.
- **A surface therefore relies on a toolkit, and that is not a lapse.** It is reliance of the same kind as the
  reliance on .NET, taken on purpose, in order to offer a surface at all.
- **Dependence points upward.** A surface depends on the substrates, as will anyone who builds on Sky Omega. The
  substrates depend on no surface.
- **A surface is made to be replaced.** When a toolkit has to go, the surface is written again and the substrates
  are untouched. That is what keeps the reliance from binding us.

The user interface is not substrate level. Its measure is not the four axes but how easily it is replaced.

### The rule

- **A surface application** is a project that is a process's entry and draws for a human: a window on a desktop, a
  screen on a phone or tablet. Today there is none in the solution; `Mira.Desktop` would be the first.
- **It may take what its device's system does not give and it cannot be a surface there without.**
  - Everywhere that is one user interface toolkit: the one that draws it on the systems it runs on. Avalonia on the
    desktop. MAUI on iPhone and iPad, if Mira ADR-004 D7 is accepted.
  - On iPhone and iPad it is also the ssh protocol. A desktop system has `ssh` as a program, and a terminal there
    starts it like any other. An iPhone or iPad gives an application neither other programs nor ssh, so every
    terminal for them brings its own. The device is a surface, and what it withholds is part of what makes it one.
    The desktop application takes no ssh library.
  - The test for anything further is the same: a system we run on gives it, this one does not, and the surface cannot
    exist there without it. What the BCL gives, or what only makes our own work shorter, does not pass.
- **The toolkit is not weighed on the four axes.** They are the substrates' rule, and the user interface is not
  substrate level. What is held to account is our own code: how much of it the toolkit touches.
- **Nothing of it reaches down:**
  - no type of the toolkit appears in a library below the application;
  - what is not drawing or input lives in libraries that follow the four axes. The terminal's screen, its parser and
    its connection to a process use the BCL only, and so do `DrHook.Wire` and `DrHook.Viz` already.
- **The application stays small enough to write again.** This is Axis 4 turned on ourselves. Were the toolkit
  withdrawn, what we would write again is the application's drawing and input, on another toolkit, in weeks. The
  record of each toolkit says how much code that is.
- **Every line that names a type of the toolkit is in the application's own project.** That holds for every
  component's view: the terminal's, DrHook's, Mercury's. There are no view libraries beside it. Should they be wanted
  later, that is a change to this rule, and the count below still covers them.
- **Each is recorded** in the ADR that brings it in: the packages, pinned to an exact version; what it is for; how
  much of our code depends on it; what we would do were it withdrawn.
- **The count is kept.** "How much of our code" is all of our code that names a type of the toolkit. An ADR that
  adds a view to the application states the new count, and that is when "small enough to write again" is looked at.
  No number is set as a limit now.
- **Any other package in a surface application faces the four axes.** This amendment admits what the test above
  admits and nothing else.
- **What speaks a protocol to another machine sits behind a seam of ours.** The terminal is given its connection
  (Mira ADR-004 D7) and does not know the library behind it. A library that handles keys and checks a host's identity
  is recorded with who maintains it and how its faults are made known.

### What it does not change

- The substrates' rule, and Mercury's and Minerva's zero packages.
- **The rule for Lucy, James and Sky.** Cognition is substrate level, and sovereignty applies. The four axes hold
  for them as for Mercury, Minerva and DrHook.
- **The rule for what of Mira is not a surface application.** Of the components this ADR's scope names, Mira alone
  has a layer the axes do not weigh, and only in the project that draws. Her libraries follow the four axes.
- The host layer's rule above.
- Test projects and the programs under `poc/`, which were never in scope.

## Alternatives considered

**Strict BCL-only (`System.*` literally).** Rejected: too brittle. Forces reimplementation of substrate-irrelevant infrastructure (e.g., the Diagnostic IPC client) for the sake of a categorical line. Engineering effort is spent without measurable improvement in substrate independence. Mercury and Minerva have implemented this line; DrHook v1 did not, and the resulting anomaly produced 6 weeks of latent churn (the original DrHook.Engine concept, the routing asymmetry between Mercury and DrHook MCP servers, the ADR-006 draft).

**Free-for-all on Microsoft-shipped NuGets.** Rejected: erases the line between substrate primitives and application frameworks. Would admit `Microsoft.Extensions.DependencyInjection` and lock substrates to a specific DI philosophy, defeating the substrate-independence value at its core.

**Trust-by-vendor (any Microsoft NuGet is allowed).** Rejected: conflates vendor reputation with substrate-grade dependency fitness. Microsoft has shipped and deprecated app-stack packages on independent timelines (Silverlight is the easy example, but more usefully: parts of WCF on Linux/Mac, WPF on Mac, parts of WinForms cross-platform). Same vendor isn't enough; the package's *position within the vendor* matters.

**Case-by-case judgment without a written rule.** Rejected: the original DrHook v1 NuGet decision was case-by-case, and the result was a latent anomaly that consumed substantial discussion in 2026-04-17 (the original DrHook.Engine concept), 2026-04-30 (the substrate-discipline framing in ADR-006), 2026-05-16 (the deferred-to-1.8.x roadmap amendment), and 2026-05-18 / 2026-05-19 (this policy review). A rule eliminates recurrence of that pattern by making the question answerable on first contact.

## References

- `docs/adrs/drhook/ADR-006-drhook-engine.md` — first ADR to be amended under this policy; engine scope narrows to Layer 3
- `docs/limits/drhook-testability.md` — substrate testability constraint, independent of this policy
- `poc/drhook-engine/README.md` — PoC scope narrowing follows from this policy
- `poc/drhook-engine/findings/01-ipc-protocol-survey.md` — characterization of the admitted dependency's wire protocol
- Mercury session 2026-05-17 decision `drhook-engine-poc-direction` — pre-policy framing; the substrate-independence intent stands, the strict-BCL operationalization is superseded by this ADR
- Mercury session 2026-05-19 (this date) — policy decision recording
- Mercury obs 2026-04-06 `dh-001` and the dh-010 correction (2026-05-17) — the trust-but-verify pattern that motivated the explicit axis-3 stability-mechanism test
- `CLAUDE.md` — "Mercury has no external dependencies (BCL only)" — the original framing this ADR refines
- `AI.md` — substrate-independence narrative for external readers
