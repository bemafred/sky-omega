# Working in Sky Omega

## Commit provenance

Use a scoped subject such as `docs(mercury): explain Cognitive store ownership`.
In the body explain why the change was needed and what evidence supports it.
Keep Git trailers together in a final paragraph separated by a blank line.

For agent-assisted commits, record the following information. Use the actual
values for the work being committed. Never copy another agent's identity.

- `Co-Authored-By` identifies the contributor using an established Git name and
  email. A local address is a Git label and makes no claim to a GitHub account.
  If no address is established, omit this trailer and retain the Agent trailer.
- `Agent` names the logical contributor, for example Sky, Sky Omega or Sky ZBook.
- `Provider` names the inference provider. `Model` records the most specific
  model and version exposed for that work. Use `Model-Revision: unavailable`
  when the exact revision cannot be established.
- `Host` names the machine where the work ran, even when a remote service
  creates the commit. Preserve the existing Host convention in CLAUDE.md.
- `Session` records a shareable session reference when available. Preserve
  existing provider-specific trailers such as Claude-Session where applicable.
  Use `Session: unavailable` if no public reference is available.
- `Contribution-Id` is a UUID generated once per related set of changes. Reuse
  it across revisions of that work. A commit SHA identifies an individual
  revision. The UUID does not identify a provider session.

Never infer a model from a client version or publish credentials, private
session links or raw conversation content. For multiple contributors, repeat
the relevant attribution fields for each. Preserve existing attribution when
amending history. Where provenance is uncertain, say so explicitly.

Before publishing, inspect the complete message with `git log -1 --format=%B`
and check the paths with `git show --stat -1`. After publishing through an
integration, verify the remote message too. The authenticated GitHub account
may differ from the contributor.
