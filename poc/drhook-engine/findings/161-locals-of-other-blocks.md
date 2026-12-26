# Finding 161 — the locals of blocks the stop is not in

2026-12-26, omega. A test for [finding 160](160-values-read-as-what-they-are.md) found two locals named `nothing` at one stop. The other belongs to an earlier block of the method.

`drhook_locals` listed the locals of every block of the method, in scope or not. That was meant so ([finding 26](26-probe-18-outcome.md)), on the assumption that one out of scope
reads as no value. It does not: it reads as its slot's content, a zero or what the block left there. With one name in two blocks, `drhook_expand` and a condition took the first in the
symbols, which could be the wrong one, without saying so.

The symbols say where each block starts and ends, and the frame says where it stands, so only the blocks that hold the frame's position count now: for the listing, for expanding, for
conditions, and for the names of locks in `drhook_threads`. In a caller's frame the position can be the one after the call, at which its block may end; that block counts too.

A local that is in scope but not assigned yet is still listed, with its type's zero.
