# Finding 168 — on .NET 11 an exception stop was in the runtime's own code

2026-12-26. CI 51996908013: `ChainsTest` failed in every job whose targets ran on .NET 11, and passed in the one with .NET 10 alone. Probe 161 measured it on omega.

| Stop | .NET 10 | .NET 11, before |
|---|---|---|
| first chance | the method that threw | `System.Runtime.EH.DispatchEx`, then `RhThrowEx`, then the method that threw |
| a handler was found | the method that threw | the same |
| unhandled | the method that threw | `DispatchEx` and `RhThrowEx` above it |
| a breakpoint in an exception filter | filter, its method, the method that threw | three `System.Runtime.EH` frames between them |

DrHook takes the newest frame for the place of the stop. So on .NET 11 `drhook_locals` showed the runtime's `frameIter` and `exInfo` instead of the program's variables, the reply's top frame was `DispatchEx`, and a
step over from a throw ended one statement later than on .NET 10. A program built for .NET 10 that rolls forward to 11 had it too.

## Now

The walk of a thread's frames leaves out `System.Runtime.EH` of `System.Private.CoreLib` wherever it stands (`Frames.IsExceptionHandling`), so an index means the same frame in every reply. Probe 161 gives the same stops, variables and
steps (over, into, out) on both, but for `System.Environment.CallEntryPoint` below `Main` on .NET 11, which stays.

An exception that the runtime makes itself, as a division by zero, has the runtime's `ThrowHelpers` frame above the program's method on both versions. That is as before: `frame: 1` reads the program's.

## Why it was pushed

The suites on omega and the two VMs ran before the push, with their targets on .NET 10 alone. CI runs the integration tests a second time with `DOTNET_ROLL_FORWARD=LatestMajor`. The checks before a push now do that too.
