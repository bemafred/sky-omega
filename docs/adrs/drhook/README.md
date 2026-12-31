# DrHook Architecture Decision Records

Intent and rationale: [ADR-004 — DrHook: Runtime Observation Substrate](../ADR-004-drhook-runtime-observation-substrate.md)

| ADR                                                              | Title | Status |
|------------------------------------------------------------------|-------|--------|
| [ADR-001](ADR-001-breakpoint-registry.md)                        | Breakpoint Registry | Completed |
| [ADR-002](ADR-002-expression-evaluation.md)                      | Expression Evaluation | Completed |
| [ADR-003](ADR-003-mcp-sdk-adoption.md)                           | MCP SDK Adoption | Completed |
| [ADR-004](ADR-004-step-run.md)                                   | Process-Owning Stepping | Completed |
| [ADR-005](ADR-005-expression-evaluation-diagnosis-correction.md) | Expression Evaluation Diagnosis Correction: netcoredbg, Not CoreCLR | Superseded by ADR-006 |
| [ADR-006](ADR-006-drhook-engine.md)                              | DrHook.Engine — Native ICorDebug Replacement for netcoredbg | Completed |
| [ADR-007](ADR-007-teardown-concurrency-test-debug.md)            | Teardown and Concurrency Hardening; Substrate-Aligned Test-Runner Debugging; Integration-Test Mechanism Characterization | Accepted · teardown replaced by ADR-016 (2026-12-14); Phase 9 open |
| [ADR-008](ADR-008-process-lifecycle-discipline.md)               | Process Lifecycle Discipline — Natural Exit by Default; Explicit `Abandon` for Forced Termination | Completed · Decisions 1 and 3 superseded by ADR-016 6.2–6.3 |
| [ADR-009](ADR-009-test-debugging-mcp-surface.md)                 | Test-Debugging MCP Surface — MTP-First Launch + Universal Attach + Project-Aware Mode Selection | Superseded by ADR-010 |
| [ADR-010](ADR-010-mcp-tool-surface-redesign.md)                  | MCP Tool Surface Redesign — Semantic Naming and Established-Debugger Alignment | Accepted |
| [ADR-011](ADR-011-lifecycle-console-dashboard.md)                | Debug-Session Lifecycle (stop/detach/kill) and Debuggee Console I/O — Isolation, Surfacing, and the DrHook Dashboard | Completed |
| [ADR-012](ADR-012-debug-state-surfaces.md)                       | Debug-State Surfaces — a Surface-Agnostic Model and its First Human Views (TUI Dashboard, Avalonia Sibling) | Proposed · Phases 1–4 built (Phase 3 and 4 in 1.8.11) · Q8 (a) built · Q2/Q5 resolved · open: Phases 5–6, Q3 commands, Q8 (b)/(c) |
| [ADR-013](ADR-013-value-type-refstruct-inspection.md)            | Inspection of Value Types and Ref Structs — VALUETYPE + BYREF Field Expansion, Span-Aware Expression Evaluation | Completed |
| [ADR-014](ADR-014-inspection-fault-containment.md)              | DrHook Inspection Robustness — Value-Type Read Safety and Fault Containment (a frame's shape must never crash the engine) | Completed |
| [ADR-015](ADR-015-run-until-anomaly.md)                          | Run-Until-Anomaly — Repeat-Until-Failure Driving with Freeze-on-Catch for Intermittent Runtime Bugs | Proposed |
| [ADR-016](ADR-016-debugger-resilience-and-recovery.md)           | Debugger Resilience and Recovery — DrHook Stays Dependable When Its Target Is Not | Accepted · Step 6 decided 2026-11-20; Step 7 under way |
| [ADR-017](ADR-017-debugging-a-process-tree.md)                   | Debugging a Process Tree — a Breakpoint in a Worker, from the Supervisor's Session | Accepted |
| [ADR-018](ADR-018-debugging-a-multi-threaded-target.md)          | Debugging a Multi-Threaded Target — What a Stop Shows of Each Thread, Choosing One, and What a Step Does to the Others | Accepted |
| [ADR-019](ADR-019-a-monitor-beside-every-debug-session.md)       | A Monitor Beside Every Debug Session — a Standing EventPipe Session of GC Events, Summarized in Every Reply | Accepted |
| [ADR-020](ADR-020-an-evaluation-the-target-does-not-return-from.md) | An Evaluation the Target Does Not Return From — Report Where It Is Held, Abort What Can Be, End the Session Cleanly | Completed |
| [ADR-021](ADR-021-a-step-the-machine-loses.md) | A Step the Machine Loses — Catch the Target with Breakpoints Beside the Step, and Say So | Superseded by ADR-024 |
| [ADR-022](ADR-022-a-step-follows-the-call.md) | A Step Follows the Call, Not the Thread — Stepping in Async Methods | Accepted |
| [ADR-023](ADR-023-an-evaluation-runs-alone.md) | An Evaluation Runs Alone, and What Stops Meanwhile Has Its Turn | Accepted |
| [ADR-024](ADR-024-a-step-made-of-breakpoints.md) | A Step Made of Breakpoints — on Windows arm64 DrHook Steps Without .NET's Step | Accepted |
