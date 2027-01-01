# ADR-023: An Evaluation Runs Alone, and What Stops Meanwhile Has Its Turn

**Status:** Accepted — 2026-12-31. It changes decision 7 of [ADR-020](ADR-020-an-evaluation-the-target-does-not-return-from.md).
Decisions 1 to 7 are built (2026-12-31), from the prototype that was measured on a branch of its own, with tests that fail without
them. What has to be closed before this is Completed is listed under "Open questions".

## The question

A condition, a log message or an expansion can call code of the program, and the program has to run for that. What do its other
threads do meanwhile, and what becomes of their stops?

## The principle

An evaluation is the debugger's question. It is not part of the program's logical flow. So that flow does not go on while the
question is answered: the other threads stand, and a stop of theirs is neither lost nor taken for part of the answer. Where the
program has to run for the answer, DrHook lets run as little of it as it can, loses no stop without a word, and says what ran.
(Martin's reasoning at the acceptance, 2026-12-31, was that an evaluation "is run on behalf of the debugger"; that the flow then
stands still is what it leads to.)

A condition that needs other threads cannot be made harmless from outside. The program goes on for it, and what is seen after is
not what was there before.

## Context

Today all of them run, and a stop of theirs is passed over and told (ADR-020, decision 7).
[Finding 176](../../../poc/drhook-engine/findings/176-a-condition-that-runs-code-misses-hits.md) measured what that costs where
several threads come to one breakpoint: a condition that calls a plain getter judged about 1 hit in 5, and a step on another thread
ended elsewhere every time.

ADR-020 noted that holding such a stop for later "would need a session that keeps several stops at once". It needs less than that.
If the thread stands still where it stopped, its stop is as good later as it was then, and can be told next: that is how .NET itself
tells several stops that came at once.

.NET expects a debugger to freeze the other threads during an evaluation, and tells it when the evaluated code needs one of them
(`Debugger.NotifyOfCrossThreadDependency`).

## Decision

1. **While an evaluation runs, the program's other threads stand still** (`ICorDebugController::SetAllThreadsDebugState`).
2. **They run when the evaluated code needs them:** when .NET says so, or when 200 ms have gone by without the evaluation's end, for
   not every such wait is told. The 200 ms say only that no answer came. They decide nothing about order.
3. **A thread that comes to a stop of its own meanwhile stands there until its turn.** When the evaluation is over, its stop is
   judged and told like any other, before the program runs on. So no hit is missed, and a step that ends meanwhile ends where its
   thread stands.
   - *Whose stop it is, is judged once, when it comes.* Where a step is made of breakpoints (ADR-024) the step is over when its end is
     judged, and the same hit judged again at its turn would be the hit of no step.
   - *A step that has reached its end has reached it while its thread stands there,* also when other threads run on meanwhile.
   - *A kept end of a step is no stop once that step is given up:* the caller has by then taken another stop, and stepped or run on
     from it.
4. **As a last resort all of them run,** after another second: the evaluated code may need the very thread that stands at a stop.
   Those stops are then passed over and told in `passedOver`, as today. The second counts from when the others began to run,
   whether .NET had said so or the 200 ms had gone by.
   - *As first built it did not:* where .NET had said so, the second counted from the evaluation's start and was over with the
     200 ms. An evaluation that waited for a task for more than 200 ms had the stops beside it passed over, and the reply said that
     a second had gone by. It showed on a slow machine: 4 of a test's 200 hits on GitHub's macOS arm64 runner (Build and test
     52957971696), and 5 to 29 of 200 in each of 12 runs on omega at background priority, where 12 of 12 runs judged all 200
     once it was mended (2026-12-31). Probe 171 was measured again after that: see *As built*.
5. A breakpoint inside the evaluated code is passed over and told, as today.
6. **.NET is asked to tell of such waits only while an evaluation runs.** Each telling halts the program, and an async call sends
   one when it first waits.

7. **The reply says when the other threads had to run for an evaluation** (decisions 2 and 4): the program has then gone on while it
   was looked at. `othersRanForAnEvaluation` names the expression that ran code, why the others ran (.NET said so; it had not ended
   alone in 200 ms; the threads at a stop ran too), and how many times. When a limit went by it also names the newest methods the
   evaluated code stood in. That showed, the first time the tests ran with a target on .NET 11, a wait .NET does not tell of: the thread
   that queues a task's work can stand in the thread pool's own semaphore, where it wakes a worker (`LowLevelLifoSemaphore.WakeOneCore`
   under `PortableThreadPool.EnsureWorkerRequested`), until the others run. 1 or 2 of 200 evaluations took the 200 ms for it on omega,
   none on .NET 10. It waits for a mutex of the operating system's, which .NET cannot tell of. Five samples of the target at the
   200 ms, on omega with .NET 11.0.1 (2026-12-31): each time the evaluation's thread stood in `pthread_mutex_lock`, entered from
   managed code, and a worker of the pool was held by the runtime where it came back from its wait in that semaphore
   (`JIT_PInvokeEndRarePath`, `Thread::WaitForDebugSuspendHelper`). A wait on a condition returns with its mutex held, so the held
   worker has the mutex of the very blocker the evaluation's thread is to wake; that it is the same mutex is concluded from the code,
   not read. The 200 ms are what ends it. The prototype told only of the stops that were passed over.

The same holds for an evaluation the user asks for at a stop, `drhook_expand` with `evaluateDisplay` for example.

Decisions 1 and 2 are one decision in two halves: without the second, the first would never end where the evaluated code waits for a
lock that a standing thread holds.

8. **A program that does not halt when DrHook asks it to is lost.** Decisions 2 and 4 halt the program while the evaluation runs, and
   so does the abort of an evaluation that has not returned (ADR-020). The request is .NET's `Stop`, which waits for the program
   without a limit of its own, and whatever is asked next waits behind it. So a program that has not halted within 15 s, the time a
   detach gives the same request, ends the session as a lost debugger does (ADR-016 6.8), with the cause `HaltNotAnswered`: nothing more
   is asked of .NET, a program DrHook launched is ended, and one it attached to is left. *Added 2026-12-31.* Until then the session
   went on after 5 s as if the program ran, and asked for the evaluation's abort, which never returned: a session in drhook-mcp
   was discarded after 45 s with no cause, and a session in a test or a probe stood for ever
   ([finding 180](../../../poc/drhook-engine/findings/180-a-target-that-does-not-halt-for-an-evaluation.md)).
9. **A program that cannot halt is told as that, where it can be read.** On Windows arm64 .NET's own pass over a breakpoint can leave a
   thread running where there is no instruction, with every exception it raises there ignored (finding 180): the program can then
   neither halt nor end, and .NET answers no request that needs its halt. Nothing of it can be asked of .NET, so DrHook reads the
   operating system's record of each thread: where it stands, the word there, the kind of memory, and the record of the last exception
   under its stack pointer. A thread that stands at a word that is no instruction, in memory of no module, where it has raised
   "illegal instruction" already, is such a thread (`ThreadAtNoInstruction`); no time is measured, and a thread that only passes is not
   taken for one. DrHook looks when the halt of decision 8 is not answered, and the loss then names the thread in place of "why is not
   known". It looks too when a pause has no answer, and when a launch, an attach, a continue or a step has had no stop in the time it
   waits: the session then ends as a lost debugger with the cause `ThreadAtNoInstruction`, for a request for the halt would never
   return. A session that is driven directly asks for the look itself (`DebugSession.LookForAThreadAtNoInstruction`); it is not part of
   every wait, for each thread is held for the length of a reading, and a caller that waits in short slices would hold them again and
   again. *Added 2027-01-01.* A failure that is not DrHook's to mend has to be told as what it is, at the moment it happens: that is
   what lets a test that meets it end as inconclusive by that cause, and every other failure stay a failure (Martin, 2027-01-01).

## What it costs

Probe 171 on omega, 8 threads at one breakpoint, the time for all hits, .NET 10.0.16 and 11.0.1:

| The condition | Today | With the prototype |
|---|---|---|
| reads locals only, 200 hits | 1.8 and 2.5 s | 1.9 and 2.5 s |
| calls a plain getter, 200 hits | 2.0 and 2.7 s | 2.2 and 2.5 s |
| waits for a task, 200 hits | 2.1 and 2.7 s | 6.1 and 6.6 s |
| takes a lock other threads hold now and then, 200 hits | 6.0 and 5.6 s | 6.6 and 3.5 s |
| collects garbage, 200 hits | 2.0 and 2.2 s | 2.1 and 2.8 s |
| waits for the finalizers, 80 hits | 1.0 and 1.0 s | 19.5 and 19.7 s |

- **Where the evaluated code needs another thread it takes longer**: about 20 ms more for each hit when .NET tells of the wait (a
  task), and the whole 200 ms when it does not (the finalizers; by its times also a contended `lock` on .NET 10).
- **An evaluation alone is not slower.** With one thread, 25 hits and a getter: 191 to 205 ms today and 189 to 209 ms with the
  prototype, three runs on each runtime.

## Alternatives

- **Leave it, and document it.** A conditional breakpoint that misses four hits in five gives a wrong picture, even if a field of the
  reply says so.
- **Freeze only, and pass over what stops.** The first version of the prototype. It still missed hits (55 of 200 judged): they
  already wait in .NET's queue when the evaluation begins.
- **Never let the others run.** An evaluation that needs a lock another thread holds would then never end, and .NET cannot abort a
  thread that waits for a lock (ADR-020, decision 4).
- **Give the evaluation up when it needs another thread, and stop with that said.** It holds the principle strictly, but only where
  .NET tells of the wait (a task). For a lock or the finalizers .NET tells nothing and the others have to run anyway.
- **A setting that chooses between these.** The old way has no use: it only loses hits. The strict way could not be kept, for the
  reason above. And a setting would be a flag for behaviour. What a setting would give, to know whether the program was disturbed, is
  given by telling (decision 7).

The first three ways were measured against each other on omega (probe 171, 8 threads, a condition that calls a plain getter, hits
judged of 200): all run and their stops are passed over, 35 to 40; the others stand and a stop that comes is passed over, 55; the
others stand and a stop keeps its turn, 200.

## What it does not cover

- **A thread that is created while the evaluation runs is not frozen.** It runs until its first stop, and stands there (decision 3).
- **A condition whose code needs a thread of the pool, while the pool's threads stand at the breakpoint.** See open question 1.

## Open questions

1. **The pool.** When the evaluated code waits for work on the thread pool, and the pool's threads are the ones that came to the
   breakpoint, the work has no thread to run on until the last resort lets all run. Hits are then still missed: 47 to 64 of 80 judged,
   and 25 to 32 of 80 when every pool thread keeps its work (today 12 to 14 and 8 to 10); as built 57 to 63 and 26 to 32 (see "As built").
   *Decided 2026-12-31:* it stays so. The reply says so in
   `passedOver`, and DRHOOK.md says which conditions are safe. It is filed in the limits register
   ([a condition that needs a thread at a stop](../../limits/drhook-condition-that-needs-a-thread-at-a-stop.md)), and looked at
   again when a debugging session of ours meets it, or when the pool's own wait can be told by an event. The other way is to wait longer for the pool to add a thread, and that
   is a wait whose length nothing in the program tells.
2. **The two limits, 200 ms and one second, are chosen and not measured** on the slower machines. They have to be before this is
   Completed. *Measured 2026-12-31, as built:* an evaluation that needs no other thread never took the 200 ms on omega-ubuntu or
   omega-windows. The test of the plain getter asserts that nothing else ran, and passed there on both runtimes; 200 such hits took
   0.5 s and 1.2 to 1.6 s. Not measured: a machine under load, where an evaluation alone could take 200 ms; the others would then
   run, and the reply would say so.
3. **Windows arm64, a contended lock on .NET 10.** 200 hits took 48 s with the prototype, twice, against 11 s without and 9.5 s on
   .NET 11. In an earlier run 198 of 200 hits were judged once on .NET 11. Neither is explained. As built: 40 s on .NET 10 and 9.4 s on
   .NET 11, 200 of 200 judged on both: the whole 200 ms for each hit on .NET 10. *Explained in part, 2026-12-31:* probe 171 now prints
   why the others ran, as the session told it. On .NET 10.0.16 .NET never says that the evaluated code is about to wait for a lock
   another thread holds, on any of the three machines: each such evaluation stands in `Monitor.Enter_Slowpath` until the 200 ms have
   gone by (25 of 200 hits on omega and on omega-ubuntu, 100 of 200 on omega-windows). On .NET 11.0.1 .NET says so each time (94, 21
   and 87 times), and the others run at once. So the cost on .NET 10 is the 200 ms at every hit that meets the lock held, and Windows
   arm64 meets it held four times as often. Not explained: why it does, and why the case takes 13 s there on .NET 11, where nothing
   waits for the 200 ms.
4. **A condition evaluated on a thread whose own step is under way** (ADR-024, decision 4) was wrong on Windows arm64 and is mended
   (see "Evidence"). It is checked by probe 170's scenarios alone; the tests of ADR-024 have to be run with this before it is
   Completed. *Done 2026-12-31:* the whole suite, ADR-024's tests in it, passed on omega-windows with this built, twice, with targets on
   .NET 10 and on .NET 11.
5. **One test stated ADR-020's decision 7.** *Done 2026-12-31:* it is `AGetterThatNeedsAThreadAtABreakpoint_LetsItRun_AndItsStopIsPassedOverAndTold`
   now and states the last resort; `EvaluationRunsAloneTest` has the three tests of the rule itself.
6. **A thread that .NET does not halt.** Decision 3 leans on a thread standing at its stop until its turn. .NET can pass a thread
   over when it halts the program, and that thread runs on
   ([finding 179](../../../poc/drhook-engine/findings/179-a-hit-told-after-its-thread-ran-on.md)). DrHook says so at such a hit and
   judges without the frame. The two are not measured together: probe 180's program with a condition that runs code, before this is
   Completed. *Measured 2026-12-31:* probe 180's way `getter`, 12 threads let go together at a line whose condition calls a getter and is
   never true, 1,200 hits a session, 600 sessions on each runtime on omega. On .NET 10.0.16 4 sessions had one hit told after its thread
   had run on, on .NET 11.0.1 2. Each was one stop that says so, with one anomaly, and is counted with the hits; in all 1,200 sessions the
   hits were the program's passes, no stop was passed over, and nothing else ran for the getter. The same on the other two machines,
   300 sessions on each runtime, as built with the mends of 2026-12-31: on omega-ubuntu (tiered compilation off, finding 178) 2 sessions
   with a hit told late on .NET 10.0.16 and 1 on .NET 11.0.1, on omega-windows 1 and none; in all 1,200 sessions the hits were the
   program's passes, and nothing else was told.

7. **A program that does not halt, on GitHub's Windows arm64 runner.** About one session in twenty of probe 183 there in one run and
   one in a hundred in another, none on the other five runners or on omega-windows. Read from a dump of one on 2027-01-01
   ([finding 180](../../../poc/drhook-engine/findings/180-a-target-that-does-not-halt-for-an-evaluation.md)): one thread of the
   program runs for ever inside .NET's own pass over a breakpoint, because the processor's single step that ends the pass did not come,
   and .NET ignores every other exception there. DrHook's freezing of the threads (decision 1) is not what keeps the program from
   halting: no thread is held. Decisions 8 and 9 end such a session and name the thread. Not read: what takes the single step away.
   Finding 177 has .NET's own halting signal meet a thread at that place, and each halt that decisions 2 and 4 ask for sends that
   signal, so how often DrHook halts may bear on how often this is met. Decision 9's reading has named the thread on the runner itself, where .NET brings the
   state about (probe run 53117620787: a step that told no end, no evaluation under way). .NET 11 has it too: the two tests whose condition runs
   code met it in 11 of 41 passes there, and in 12 of 33 on .NET 10 (DrHook proving 53177900358). Open before this is Completed: whether the
   halts bear on it, and whether DrHook should halt less readily on Windows arm64.

## Evidence

### As built

Measured 2026-12-31 on the engine with decisions 1 to 7 built, on omega (macOS arm64), omega-ubuntu (Linux arm64) and omega-windows
(Windows arm64), .NET 10.0.16 and 11.0.1.

- **The tests** of `EvaluationRunsAloneTest` fail on the engine without this: a condition that calls a getter judged 33 and 34 of 200
  hits, one that waits for a task 22 to 25 of 200, and a step beside such a condition saw 3 or 4 hits judged where at least 8 came, and
  once ended a statement late. With this they pass on the three machines, on both runtimes, as does the rest of the suite (175
  integration tests).
- **Probe 171**, hits judged of 200, or of 80 in the last three cases, and the time for them:

| The condition | omega | omega-ubuntu | omega-windows |
|---|---|---|---|
| reads locals only | 200; 1.9 and 2.5 s | 200; 0.2 and 0.5 s | 200; 1.0 and 0.9 s |
| calls a plain getter | 200; 2.3 and 3.0 s | 200; 0.5 and 0.5 s | 200; 1.6 and 1.2 s |
| waits for a task | 200; 6.5 and 6.9 s | 200; 1.0 and 1.2 s | 200; 2.4 and 1.8 s |
| takes a lock other threads hold now and then | 200; 6.7 and 3.3 s | 200; 6.4 and 0.7 s | 200; 40.1 and 9.4 s |
| collects garbage | 200; 2.3 and 3.0 s | 200; 0.8 and 0.7 s | 200; 3.4 and 4.0 s |
| waits for the finalizers, 80 hits | 80; 20.0 and 20.2 s | 80; 17.0 and 17.2 s | 80; 21.9 and 22.4 s |
| needs the pool, whose threads give theirs back, 80 hits | 57 and 57 | 57 and 63 | 59 and 57 |
| needs the pool, whose threads keep theirs, 80 hits | 28 and 28 | 30 and 28 | 32 and 26 |

  Each pair is .NET 10 and .NET 11. Every hit that was not judged was told as passed over. The last two rows are from after the
  mend of decision 4's second (before it: 63 and 62, 57 and 63, 57 and 70; and 20 and 23, 30 and 30, 29 and 25). The other rows'
  counts were the same after it, and their times are from before it.

### The prototype

The prototype is the branch `prototypes-on-develop` (`ea1f0d00`) of a scratch clone on omega: `develop` of 2026-12-30 with both
prototypes, this one and ADR-022's. The probes are in the repository; the prototype's code is not.

**Probe 171, does a condition see each hit:** 8 threads come to one breakpoint whose condition is never true, 200 or 80 times in
all. Hits judged, on .NET 10.0.16 and 11.0.1:

| The condition | Today (finding 176) | omega, macOS arm64 | omega-ubuntu, Linux arm64 | omega-windows, Windows arm64 |
|---|---|---|---|---|
| reads locals only | 200 of 200 | 200 of 200 | 200 of 200 | 200 of 200 |
| calls a plain getter | 35 to 40 of 200 | 200 of 200 | 200 of 200 | 200 of 200 |
| waits for a task | 22 to 28 of 200 | 200 of 200 | 200 of 200 | 200 of 200 |
| takes a lock other threads hold | 20 to 33 of 200 | 200 of 200 | 200 of 200 | 200 of 200 |
| collects garbage | 26 to 36 of 200 | 200 of 200 | 200 of 200 | 200 of 200 |
| waits for the finalizers | 9 to 12 of 80 | 80 of 80 | 80 of 80 | 80 of 80 |
| needs a thread of the pool | 12 to 14 of 80 | 62 and 62 of 80 | 63 and 47 of 80 | 57 and 64 of 80 |
| needs a thread of a pool that is full | 8 to 10 of 80 | 31 and 26 of 80 | 29 and 25 of 80 | 29 and 32 of 80 |

"Today" was measured on omega. The hits that are not judged are told as passed over, in every case.

**Probe 170, what a step meets on its way:** 53 scenarios, among them a step beside a breakpoint whose condition runs code or needs
another thread, on 1 to 12 threads. All 53 as expected on the three machines, twice on each runtime, but for one scenario in one
run on omega and one run on omega-windows; neither is of an evaluation (ADR-022, "Evidence" and its open question 5).

**Windows arm64 needed three mends,** each read from a trace. There a step is made of breakpoints (ADR-024), and a hit of one of
them is the step's end only while the step lasts:

- A kept stop was judged again at its turn. The step's end, kept while another thread's condition was evaluated, was by then the
  hit of no step, and the program ran to its end: 20 to 23 of probe 170's 53 scenarios.
- A step that had reached its end, with the user's breakpoint at the same place still to be judged, forgot it when another thread
  ran on, and ended one statement late: 8 of 53 scenarios, each with a condition that needs a thread.
- The end of a step that was given up before its turn would have been told. This one is read from the code and was not seen in a
  run.

With .NET's own step, on the other platforms, none of the three shows: its judgment keeps no state.

The answers are kept on omega under `~/diag/proposals-out/`, the traces beside them.
