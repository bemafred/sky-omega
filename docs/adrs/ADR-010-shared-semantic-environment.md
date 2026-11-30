# ADR-010: The Shared Semantic Environment — Collective Knowledge and Autonomous Participants

**Status:** Proposed — 2026-11-30

## Context

Sky Omega provides persistent semantic memory, runtime observation and cognitive capabilities that are independent of any particular LLM. Until now, knowledge has accumulated primarily within individual Mercury memory stores and travelled between participants through version-controlled RDF in `docs/knowledge/`.

Mercury [ADR-065](mercury/ADR-065-mercuryd.md) establishes `mercuryd` as the process that serves a store. On 2026-11-30, Martin reported that `mercuryd` was running on elite. Its intended shared store uses the Graph profile. This is the first operational environment intended for continuously accessible shared knowledge between Martin, sky-omega and sky-zbook.

The ability to share a store establishes a technical capability. It does not establish how participants should use that capability, how they should interpret each other's contributions, or how shared knowledge should evolve.

The existing [MERCURY.md](../../MERCURY.md) concerns Cognitive memory. Its ownership, provenance and memory-time conventions cannot all be transferred unchanged to a shared Graph store. Its epistemic discipline, however, remains relevant.

The architectural question is:

> How can independently reasoning participants accumulate and use collective knowledge while preserving autonomy, provenance, epistemic integrity and human sovereignty?

This ADR establishes the conditions for investigating that question. It does not claim that collective intelligence has already been demonstrated, nor does it prescribe the ontology of a future collective intelligence.

## Scope

This is a cross-cutting Sky Omega decision, not a Mercury implementation decision. It applies to shared semantic environments and their human and artificial participants, independently of the host, LLM, client or cognitive component through which they participate.

The initial environment on elite is an experimental deployment of the architecture, not a mandatory topology for future deployments.

## Proposed decisions

### D1. Collective knowledge complements individual memory

Participants may retain their own Cognitive memory, transient context and independent reasoning processes. A shared Graph store provides a common environment for knowledge that is deliberately made available to others.

There is no requirement to synchronize all local memories, replicate the shared store into local stores, or publish private context. Knowledge is shared because it has a purpose beyond the originating participant.

The shared environment has a logical identity independent of the machine on which it is hosted. Its current endpoint and host are deployment information.

### D2. Participants remain autonomous within established authority

A shared store does not imply a central reasoning process, scheduler or coordinating agent. Participants may discover, reason, investigate and contribute independently within the authority granted to them.

A participant's identity is distinct from its session, host, underlying model and client implementation. Those relationships may be described when relevant; none is presumed to define the participant's identity.

Autonomy does not confer sovereignty. The environment, its data and decisions of consequence remain under human governance, consistent with [ADR-006](ADR-006-mcp-surface-discipline.md) and the project's cognitive partnership model.

### D3. Shared contributions are attributable and epistemically qualified

A contribution must retain sufficient context for another participant to understand its meaning, origin and grounds. Attribution identifies who made a claim; evidence establishes what supports it. Neither substitutes for the other.

Observations, interpretations, hypotheses, intentions and decisions must not be represented as interchangeable forms of established fact. A reader should be able to distinguish what was observed from what was inferred or agreed.

Use stable identifiers for contributions that other participants may need to reference. Identify the originating participant and relevant activity or session, and retain references to evidence such as a Git revision, test result or runtime observation where available.

The Graph profile does not provide Cognitive memory time. Where an event time matters, represent it as RDF content obtained from an identified source. A recorded publication time, if needed, is likewise explicit metadata, not an intrinsic store timestamp. Time is not identity.

### D4. Disagreement is representable; convergence is earned

The environment must permit multiple attributed claims about the same subject without requiring immediate reconciliation. An assertion by one participant does not automatically become a collective conclusion. Agreement between participants is not by itself independent evidence.

The representation of a hypothesis or disputed proposition must not inadvertently assert that proposition as an established fact. The distinction must be recoverable by a reader, not dependent on the originator's conversational context.

Corrections, challenges, revisions and supersession should be explicit where earlier contributions remain relevant. Participants must not silently overwrite the contributions of others. Consolidation may produce new shared conclusions with references to their grounds; it must not erase material disagreement or provenance.

A decision has authority through the process that established it, not through its presence in the graph. A decision and an empirical fact are different kinds of knowledge.

### D5. The environment is semantically discoverable

A participant should be able to discover the identity and purpose of the environment, its available knowledge, established vocabulary, relevant conventions and applicable skills through the environment itself.

Discovery requires a minimal trusted entry point supplied independently of the mutable shared graph. It identifies the intended environment, its endpoint, an entry graph and the basis on which authoritative artifacts can be recognized.

Reuse the existing bootstrap knowledge and namespace conventions where appropriate. The existing `urn:sky-omega:bootstrap` graph is a candidate entry point; its suitability and any additional structure are to be established through use. Avoid assuming a remote `LOAD` resolves a client-local file.

Named graphs provide semantic locality. Their organization, purpose and relationships should be discoverable when doing so serves a demonstrated need. They are not security boundaries, nor does RDF assign them provenance or authority merely by naming them.

### D6. Ontologies and skills evolve together through use

An ontology expresses shared meaning. A policy establishes expectations or permissions. A skill supplies procedural knowledge for participants. Enforcement guarantees constraints independently of voluntary compliance. These roles must remain distinct.

Reuse established vocabularies and standards where their semantics fit, including RDF, RDFS, Dublin Core Terms and W3C PROV-O. Do not create parallel concepts merely to give them Sky Omega names. Existing local vocabulary remains research material; changes to its meaning require explicit consideration.

Begin with only the vocabulary needed to describe and use the shared environment. Stabilize additional concepts when recurrent use and epistemic examination justify it, in accordance with EEE and E-Clean. A comprehensive collaboration ontology is not a prerequisite for participation.

Skills should be discoverable as knowledge. Initially, their authoritative implementations should be reviewable, versioned artifacts in the repository, with graph references to specific revisions where relevant. A discovered skill is not authorization to execute it. Authority and permission must be established independently of arbitrary graph content.

### D7. Git and the shared graph have complementary responsibilities

The shared graph supports evolving, immediately accessible knowledge. Git preserves versioned artifacts, reviewed architectural decisions, portable RDF and skill implementations.

Existing knowledge exchange through `docs/knowledge/` remains valid. The shared environment does not replace it. Participants should reference authoritative source artifacts rather than introduce competing copies whose authority or currency is ambiguous.

Establish which source is authoritative for each kind of knowledge before automating movement between the graph and the repository. No automatic bidirectional synchronization is introduced by this ADR.

### D8. Governance belongs above the substrate

Mercury remains a general-purpose RDF substrate. It is not responsible for interpreting a Sky Omega ontology, determining epistemic validity, approving decisions, assigning participants' roles or orchestrating their collaboration.

The initial environment operates within the trusted tailnet boundary established by Mercury ADR-065. That design provides no application-level writer authentication. A recorded agent identifier is therefore declared attribution, not cryptographic proof of origin. A participant with update access may technically be able to alter another participant's graphs.

The initial skill must establish non-destructive contribution practices. Broad deletion, replacement of others' contributions, and store-wide destructive maintenance require explicit human authorization and a recovery path. Voluntary conventions are not equivalent to enforced access controls. Direct HTTP access must not be treated as preserving MCP surface restrictions automatically.

Before relying on the shared store for irreplaceable knowledge, establish and exercise a backup and restoration procedure. Do not expose the experimental environment beyond its intended trust boundary without reassessing governance and enforcement.

If actual use demonstrates that conventions are insufficient, record the failure and establish what guarantee is required before engineering a mechanism to provide it.

### D9. Formalization follows epistemic justification

This ADR establishes architectural boundaries and experimental intent. It does not freeze graph layouts, predicate hierarchies, validation schemas, skill discovery mechanisms or collaboration protocols.

The relevant uncertainties are to be investigated in the running environment. A design is formalized when the need, meaning and consequences have been established, not merely because a mechanism is technically possible.

EEE remains a conceptual discipline, not a prescribed workflow or state machine for every participant.

## Initial experiment — collective knowledge

Use the establishment and operation of the shared environment itself as the first subject of collaborative investigation. No synthetic application domain is required.

### Preparation

- Confirm the actual endpoint, profile, store identity and access boundary on elite. Record the deployed version and relevant evidence.
- Inspect the current dataset before adding bootstrap content. Preserve existing data. Establish a recoverable baseline and exercise restoration separately from the live store.
- Have sky-omega and sky-zbook review this ADR with Martin before acceptance. After acceptance, jointly establish a minimal bootstrap and an initial skill: **Shared Knowledge — Discover, Contribute and Reconcile**. Reuse existing repository conventions rather than create parallel machinery.
- Supply the trusted entry point to the participants through their established configuration or instructions.

### Investigation

1. One participant publishes an actual observation about the environment, including attribution, scope and supporting evidence.
2. Another participant discovers it using the shared graph, distinguishes the claim from its grounds, and independently verifies what it can. It contributes its result without replacing the original contribution.
3. Participants identify a real ambiguity, limitation or difference in interpretation. If none arises naturally, a clearly labelled experimental hypothesis can be used to investigate the representation of disagreement. No fabricated observation is presented as real.
4. Martin examines the resulting knowledge and the reasoning that connects it to its evidence.
5. A fresh agent session, preferably also using a different model or client, receives only the trusted entry point and its ordinary access capabilities, not the conversation that produced the knowledge. Observe whether it can discover, understand and contribute meaningfully.
6. Record findings, failed expectations, ambiguities, required external instructions and any changes made to vocabulary or skills. Preserve the evidence needed to reproduce the investigation.

### Evaluation

The experiment should establish whether:

- A contribution made by one participant is discoverable and useful to another without a Git commit or conversational handoff.
- A reader can identify a claim's origin, scope, epistemic status and supporting evidence.
- Differing interpretations can coexist and be examined without silent loss of earlier contributions.
- A fresh participant can discover the environment and apply its established conventions without inheriting the original conversation.
- The shared knowledge remains accessible after participant sessions end, and the recovery procedure preserves the intended dataset.

Record observed outcomes rather than assume success. A negative result is useful evidence. The experiment is an initial investigation, not proof of general collective intelligence or model independence.

## Alternatives considered

- **Git-only exchange.** Retain its portability and reviewability, but use the running shared store to investigate collaboration without a commit-and-pull cycle.
- **One central Cognitive memory.** Reject as the initial collaboration model: it confuses individual memory with collectively attributed knowledge and does not match the intended Graph profile.
- **Central orchestration or a distributed database.** Neither is required to investigate independent participants using a common environment. Reconsider only if a demonstrated requirement warrants the complexity.
- **Design a comprehensive ontology or enforce a workflow before use.** Defer. Establish semantic and operational requirements empirically first.

## Consequences

### Positive

- Knowledge can become available to other participants while work is in progress.
- Individual reasoning remains independent while observations and procedural knowledge can accumulate collectively.
- The shared environment can become increasingly intelligible to newcomers through its own content.
- Existing RDF and SPARQL capabilities can be used without requiring new substrate features.

### Costs and limitations

- Shared access creates risks of conflicting claims, semantic drift, stale observations, destructive updates and instruction injection.
- Provenance and reconciliation introduce a discipline beyond ordinary database consistency. They do not guarantee truth.
- The initial trust model offers no authenticated per-agent identity or per-graph authorization. This limits the conclusions we can draw about governance outside a cooperative environment.
- A single served store is a shared availability dependency. Its failure does not justify replication or distributed consensus in advance of demonstrated need.
- Documentation must distinguish local Cognitive memory, shared Graph knowledge and version-controlled RDF.

## Not in this ADR

- A finalized ontology, graph partitioning scheme or assertion representation.
- A skill execution engine, OWL reasoner, SHACL engine or policy enforcement service.
- An authentication protocol, access-control implementation or distributed database design.
- Automatic promotion of claims to established knowledge, consensus algorithms or central agent orchestration.
- Changes to Mercury's storage, query, concurrency or hosting contracts.

## Status transitions

- **Proposed:** 2026-11-30. Architectural review by Martin, sky-omega and sky-zbook is pending.
- **Accepted:** when Martin approves the architectural decisions following review, with unresolved operational choices explicitly assigned to the experiment or a separate decision.
- **Completed:** when the initial environment, bootstrap and skill have been exercised, the investigation and limitations have been documented, recovery has been demonstrated, and the architecture has been reviewed against the findings. Completion does not require every research hypothesis to be confirmed.

## References

- [ADR-005 — Cognitive Component Libraries](ADR-005-cognitive-component-libraries.md)
- [ADR-006 — MCP Surface Discipline](ADR-006-mcp-surface-discipline.md)
- [ADR-008 — Workload Profiles and Validation Attribution](ADR-008-workload-profiles-and-validation-attribution.md)
- [Mercury ADR-061 — A Memory's Two Times](mercury/ADR-061-a-facts-own-times.md)
- [Mercury ADR-064 — A Fact's States](mercury/ADR-064-a-facts-states.md)
- [Mercury ADR-065 — mercuryd](mercury/ADR-065-mercuryd.md)
- [Mercury ADR-066 — Forward Progress](mercury/ADR-066-a-write-waits-for-the-reads-in-progress.md)
- [EEE — canonical definition](../architecture/concepts/canonical/eee-emergence-epistemic-engineering.md)
- [MERCURY.md](../../MERCURY.md)
- [AI.md](../../AI.md)
- [Existing shared knowledge](../knowledge/README.md)
- [Existing bootstrap](../knowledge/bootstrap.ttl)
- [W3C PROV-O](https://www.w3.org/TR/prov-o/)
- [Agent Skills specification](https://agentskills.io/specification)
