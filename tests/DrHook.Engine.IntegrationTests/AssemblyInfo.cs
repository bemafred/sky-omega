// Integration tests spawn target processes + attach via DrHook substrate. Running
// multiple in parallel collides on mscordbi state and process-tree lifecycle.
// Force sequential execution at the assembly level. The tradeoff (slower wall-clock
// for the whole suite) is acceptable — these are substrate-validation tests, not
// fast unit tests.

// Every test also has a 240 s limit (testconfig.json, "mstest.timeout.test"). The engine's native calls —
// attach, detach, dispose, launch — have no timeout of their own, so without it a block in one of them hangs
// the whole run silently (seen on zbook: the Linux launch path spun forever). It is longer than DrHook's own wait
// for a stop, 2 minutes (EngineSteppingSession.StopWait), so that a test hears what DrHook says when no stop comes:
// that the target runs on, or why it can neither halt nor end. At 120 s, until 2027-01-01, the limit ended the test
// at the moment DrHook would have answered, and the run showed nothing but "timed out" (Build and test 53178101893).
// A stop that does not come is a failure still, and now one with a reason.

using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]
