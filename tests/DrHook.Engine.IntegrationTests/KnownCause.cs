// A fault that is known and not DrHook's to mend, met by a test.
//
// Such a test ends as inconclusive, and only when DrHook itself names the fault: a stop, a loss or a target's end that says so. Its message is
// these words, the finding in brackets, and what DrHook said:
//
//     Assert.Inconclusive($"{KnownCause.Words} (finding 180): ...")
//
// A run prints it under the test's name, and the words tell it from a test that a platform does not have, so a run's count of them can be read
// from its output, finding by finding. tools/count-known-causes.cs does that for the test workflow's job summary: the words are a contract
// with it, so change them there too. Every other failure fails (decided 2027-01-01).
//
// So far: finding 87, the debugger library's own reaper collected a target's exit status before DrHook read it (Unix); finding 179, a hit was
// told after its thread had run on; finding 180, .NET left a thread of the target where there is no instruction (Windows arm64).

namespace DrHook.Engine.IntegrationTests;

internal static class KnownCause
{
    public const string Words = "Known cause, not DrHook's to mend";
}
