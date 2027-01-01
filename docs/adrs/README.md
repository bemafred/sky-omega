# Architecture Decision Records

ADRs document significant architectural decisions with context, rationale, and consequences.

## Cross-Cutting ADRs

Foundational decisions affecting the entire repository:

| ADR | Title | Status |
|-----|-------|--------|
| [ADR-000](ADR-000-repository-restructure.md) | Repository Restructure for Multi-Substrate Architecture | Completed |
| [ADR-001](ADR-001-sky-omega-1.0-operational-scope.md) | Sky Omega 1.0.0 Operational Scope | Completed |
| [ADR-002](ADR-002-documentation-and-tutorial-strategy.md) | Documentation and Tutorial Strategy | Completed |
| [ADR-003](ADR-003-mercury-encapsulation-and-api-surface.md) | Mercury Encapsulation and API Surface | Completed |
| [ADR-004](ADR-004-drhook-runtime-observation-substrate.md) | DrHook: Runtime Observation Substrate | Completed |
| [ADR-005](ADR-005-cognitive-component-libraries.md) | Cognitive Component Libraries — Lucy, James, Sky, Minerva | Proposed |
| [ADR-006](ADR-006-mcp-surface-discipline.md) | MCP Surface Discipline — Destructive Operations Excluded | Completed |
| [ADR-007](ADR-007-sealed-substrate-immutability.md) | Sealed Substrate Immutability — Re-create, Don't Modify | Completed |
| [ADR-008](ADR-008-workload-profiles-and-validation-attribution.md) | Workload Profiles and Validation Attribution | Completed |
| [ADR-009](ADR-009-substrate-dependency-policy.md) | Substrate Dependency Policy — Four-Axis Admission Rule | Accepted |
| [ADR-010](ADR-010-shared-semantic-environment.md) | The Shared Semantic Environment — Collective Knowledge and Autonomous Participants | Proposed |
| [ADR-011](ADR-011-dotnet-11-sdk-builds-for-dotnet-10.md) | SDK 11 Builds for .NET 10 — One Repository, Two SDKs | Accepted |
| [ADR-012](ADR-012-releases-on-github.md) | Releases on GitHub — One Version, One Build | Completed |
| [ADR-013](ADR-013-products-and-sky-omega.md) | Products, and What Is Built on Them — Mercury Is Not a Part of Sky Omega | Accepted |

## Substrate-Specific ADRs

- [Mercury ADRs](mercury/README.md) — Knowledge substrate (RDF storage, SPARQL)
- [Minerva ADRs](minerva/README.md) — Thought substrate (tensor inference)
- [DrHook ADRs](drhook/README.md) — Runtime observation substrate (ICorDebug, EventPipe)

## Cognitive Component ADRs

| Component | ADR | Title | Status |
|-----------|-----|-------|--------|
| James — cognitive orchestration | [ADR-001](James/ADR-001-epistemic-state-machine.md) | Epistemic State Machine and the Cognitive Loop | Proposed |
| James | [ADR-002](James/ADR-002-linguistic-phase-signatures.md) | Linguistic Phase Signatures and Epistemic Lubricants | Proposed |
| Lucy — semantic memory | [ADR-001](Lucy/ADR-001-semantic-memory-architecture.md) | Semantic Memory Architecture | Proposed |
| Mira — interaction surface | [ADR-001](Mira/ADR-001-interaction-surface-architecture.md) | Interaction Surface Architecture | Proposed |
| Mira | [ADR-004](Mira/ADR-004-omega-terminal-first.md) | Omega — Terminal-First Mira Application and Under-Engineering | Proposed |
| Mira | [ADR-005](Mira/ADR-005-messages-between-participants-kept-in-a-store.md) | Dialog — Messages Between Participants, Kept in a Store of Our Own | Proposed |
| Sky — language and LLM interaction | [ADR-001](Sky/ADR-001-llm-pool-architecture.md) | LLM Pool Architecture | Proposed |
