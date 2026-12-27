# Finding 169 — on Windows arm64 a thread can get stuck for ever while it passes over a breakpoint

**Status:** cause seen 2026-12-27, below DrHook and .NET's debugger interface. DrHook's part, passing up to 1,000 guards in one step, is
lowered to 10 (ADR-021 rule 8) and measured: 14 times rarer in a deep recursion, not gone.
Seen on GitHub's Windows arm64 runners alone.

## What was seen

A step over a recursion 400 deep sometimes has no stop (CI 51982809389; probe 160). It is not a lost step: the target is still in
the turn it was stepped in, and a pause has no answer in 30 s.

| Probe 160, run | Windows arm64 | Windows x64 |
|---|---|---|
| 52050546660 | 1 of 226 steps without a stop, median 5.0 s | 0 of 13,786, median 81 ms |
| 52057771941, three at a time | 3 of 648 steps, medians 5.1 to 5.4 s | 0 of 106,978, median 25 ms |

The first run's was on a full core, with no look at its thread. In the second run the probe read the target from outside. Two of the three:

| | first | second |
|---|---|---|
| program counter, 200 samples | 197 times 0x218ADA02084, in no module | 194 times 0x18407A02084, in no module |
| the word before it | `B9402FA0` | `B9402FA0` |
| the word at it | `00000000` | `00000000` |
| exception on the thread's stack | 0xC000001D, illegal instruction, at that address | the same |

## The cause

To pass over a breakpoint .NET runs a copy of the one instruction under it, in a buffer that holds 4 bytes, and stops behind it with the
processor's single-step flag (`DebuggerPatchSkip`, `controller.cpp`; `MAX_INSTRUCTION_LENGTH`, `arm64/primitives.h`; read at v11.0.1). `B9402FA0`,
`ldr w0, [x29, #0x2c]`, is such a copy. These machines lose that flag now and then (finding 154). The thread then runs on into the zeros behind
the copy, which are no instruction. `DebuggerPatchSkip::TriggerExceptionHook` answers every exception that is not a single step with
`TPR_IGNORE_AND_STOP`, so the thread goes on at the same place and takes the same exception again, without end.

The pause has no answer because no other thread may suspend this one until it has passed (`BeginDebuggerPatchSkip`), which finding 154 had
as a guess. It holds here.

## DrHook's part

A step over a recursion passed a guard at every hit, up to 1,000 until this finding (ADR-021 rule 8), and each uses the flag. So the guards, there to catch a
lost step, brought this instead, and made the step take 5 s.

Three to four stuck in 874 steps of some 1,000 passes is about 1 in 220,000 to 290,000 passes; so few events give only its size. A plain step was
lost 1 in 13,000 to 35,000 (finding 154). A step that runs on from about 10 hits is then as likely to get stuck by its guards as a
plain step is to be lost; from 1,000, some hundred times likelier.

## With the limit at 10

Probe 160 at `4ee0ed31`, run 52070348987, GitHub's Windows arm64 (Cobalt 100), three at a time. Two of the three probe processes crashed after a
lost step (the probe's own fault), so their counts are the last step number they told of:

| | limit 1,000 (both runs above) | limit 10 |
|---|---|---|
| steps | 874 | about 37,420 |
| no stop, the target stuck in its turn | 4 | 10 |
| no stop, the target ran past: lost | 0 | 2 |
| together | 1 in 220 | 1 in 3,100 |
| median time | 5.0 to 5.4 s | 36 ms |

A hundred times rarer was the estimate; it was 14. The estimate counted DrHook's guards alone. In 9 of the 10 the thread was looked at, and it stood
behind another instruction than before: `B9001FA0`, `str w0, [x29, #0x1c]`, 9 of 9, where it was `B9402FA0`, `ldr w0, [x29, #0x2c]`, 2 of 2. The
first stores what a call returned, and so stands where the deeper call comes back; the second begins a statement, where a guard stands. Read from
the encodings, not from a listing of the method. .NET steps over a call with a breakpoint of its own at the return, and each of the 400
deeper calls returns through it. That would be some 15 million passes for 9 stuck, 1 in 1.7 million, near what probe 154's C program lost of
its flags (1 in 1.3 to 1.7 million). So what is left is .NET's own step, which DrHook does not change by its limit.

The 2 lost steps, 1 in 18,700, are what a plain step loses: the guards had gone after 10 hits, as the rule says.

Windows x64 in the same run: 0 of 106,165.

## Not shown

- **The third case is not explained.** Its target was in the turn it was stepped in and answered no pause, but used no processor time, and the
  last event was an `Exception`, not a thread's end as in the others. With the limit at 10 it came once more, and there the wait gave an
  `Exception` stop: the program throws none, and a target at a stop answers no pause. A thread that runs on into other bytes than zeros
  could end so. Which exception it was, the probe did not say; it does now.
- That a user's breakpoint that stays set brings the same. .NET passes over it in the same way, so it should; probe 153 saw none in 328,513
  passes. `AHitCount_...` (CI 51730003997), fewer than three logs in 30 s, would fit, and is not shown to be this.
- omega-windows has not been seen to lose the flag, nor to get stuck.
