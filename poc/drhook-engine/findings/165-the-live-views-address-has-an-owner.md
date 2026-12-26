# Finding 165 — the live view's address has an owner

2026-12-26, omega and omega-ubuntu. Found while looking into CI 51977192243, whose own failure was a test's fixed wait.

Every DrHook session on a machine listens for views at one address, `session.sock`. Two sessions at once shared it badly:

| What happened | Consequence |
|---|---|
| Both removed the file and then bound it, at the same moment | the second got `Address already in use`: no live view for that session, and an anomaly |
| The older session ended | it removed the address of the newer one, which went on without any view being able to find it |

The second had two causes: the server removed the file whoever had it, and .NET deletes the name a Unix socket was bound to when the socket closes.

Debugging itself was never affected. Both cases are tests on `DebugStateServer`, and both failed before the change.

## Now

- A server binds `session.sock.new`, listens, and moves it over `session.sock`. A view finds the old listener or the new one, never none.
- `session.sock.owner` names the session that has the address, and is held exclusively while it changes hands. A session that ends removes the address only if it is its own.
- The newest session has the address. When it ends, an older one that still runs is not found by a new view; views already connected stay. One address for one session at a time is still the design (ADR-012).
- `session.sock.owner` stays on disk, 16 bytes or none, because removing a lock file is itself a race.

## Also seen

On Linux, in 1 of 272 cases, the answer about a target killed from outside was `unknown: another reaper collected its exit status before DrHook read it`. mscordbi's PAL reaps the target and can come before DrHook's own wait. The answer is true, and `EndedTargetTest` accepts it on Linux.

Not known: the first of these failures, on omega-ubuntu with a single test run going, was not kept with its cause. The two sessions there would have to be one that was ending and the next one starting.
