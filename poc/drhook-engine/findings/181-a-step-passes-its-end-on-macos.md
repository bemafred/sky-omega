# Finding 181: a step now and then passes its end on macOS

**2027-01-02. Seen on macOS arm64 only. Not mended, and the mechanism is not known. DrHook's stepping is unchanged.**

## What was seen

In proving run 53245722107 (macOS arm64, .NET 11) one pass of `WhileOtherThreadsMakeStopsThatAreToldToNobody` ended a step at the user's
breakpoint the step had begun at, and not at the next statement.

[Probe 185](../185-does-the-stepped-thread-stand-still.cs) walks a method of 12 statements over and over while four other threads throw and
catch. Every second statement counts in a file that the probe has mapped too, so the thread's place is known without asking .NET.

| Machine | How the method was walked | Steps or passes | Wrong, thread at rest |
|---|---|---|---|
| omega, macOS arm64 | steps made of breakpoints (ADR-024), forced | 139,030 | 9 |
| omega | breakpoints, all but the one stood at removed and set again at every stop | 38,632 | 2 |
| omega | breakpoints set once | 119,834 | 0 |
| omega | .NET's own steps, which DrHook uses on macOS | 134,768 | 1 |
| omega-windows, Windows arm64 | steps made of breakpoints, which DrHook uses there | 82,370 | 0 |
| omega-windows | breakpoints set again at every stop | 62,450 | 0 |
| omega-ubuntu, Linux arm64 | steps made of breakpoints, forced | 131,520 | 0 |
| omega-ubuntu | breakpoints set again at every stop | 90,080 | 0 |

The steps on omega: 1 wrong in 27,862 on .NET 10.0.16, 8 in 111,168 on .NET 11.0.1. Both .NETs on omega-windows; 11.0.1 alone on
omega-ubuntu, for the breakpoints set again on omega, and for .NET's own steps.

Two pictures among the steps made of breakpoints:

- **Passed.** The next statement ran, as the count shows, and no hit of the stepped thread was told. The step ended at the statement after it.
- **Told twice.** Two of the nine: the user's breakpoint the thread stood at was told once more, the count unchanged. This is the picture of
  the proving run.

.NET's own step that went wrong passed the next statement, and the thread ran on to the next round of the method. The stop there, at the
user's breakpoint, was told as the end of a step.

## What it is not

- **Not a thread that was not held** ([finding 179](179-a-hit-told-after-its-thread-ran-on.md)), which was the probe's hypothesis: the count
  stood still at every stop and agreed with the line .NET named. One such hit came in the passes with breakpoints set once, and the
  session named it.
- **Not a breakpoint the runtime refused:** the probe counts them, and there was none in the 43,050 steps and 38,632 passes since it did.
- **Not the judgment of a step made of breakpoints:** it also happens with no step at all, and in each case recorded that judgment was right
  for what it was told.

## What is open

- **Where the hit goes.** DrHook asks for the same on all three systems and only macOS loses, which speaks for .NET there or what lies under
  it. That is not proof.
- **The one case of .NET's own step** was not recorded well enough to exclude that its end was told and DrHook let the program run on from it,
  as it does from the end of a step given up. The probe records this now.
- **Why that stop was told as the end of a step.**
- **Whether macOS x64 has it.** In the proving run a step into went wrong there once, at the same step as two on macOS arm64. Two of
  those three were named finding 179.
- .NET's tracker (dotnet/runtime) was searched by the names of its functions and by what is seen, without a match.

In proving run 53245722107 a step on Windows arm64 with .NET 10 told no end in 20 s. The probe did not meet that, and it is not this finding.

## What it means for DrHook

On Windows arm64, the one place where DrHook steps by breakpoints, it has not been seen. On macOS a step can go too far about once in a hundred
thousand, in a program made to provoke it. Leaving the step's breakpoints in place from one step to the next would be the remedy to try if it
is ever seen on Windows arm64.
