// Probe 154 — is the processor's single-step flag kept? Windows only, with neither DrHook nor .NET.
//
// Why: probe 153 loses steps on the Windows arm64 runner, 6 in about 200,000, no breakpoint there, and nothing on the other
// platforms (2026-12-24). On Linux and macOS arm64 .NET emulates a single step with a breakpoint; on Windows arm64 it sets
// the processor's flag, CPSR bit 21 (src/coreclr/clrdefinitions.cmake, debug/inc/arm64/primitives.h, v10.0.16).
//
// What: each round raises an exception of its own; the handler sets the flag in the thread's context and lets it go on. The
// very next instruction must raise STATUS_SINGLE_STEP, whose handler clears the flag. The round then looks whether it came.
// Hypothesis: on the runner some never come, so Windows or the machine under it loses the flag. Refuted if as many rounds
// as probe 153 needed for several losses lose none there: then the loss is .NET's or DrHook's.
//
// omega-windows, 2026-12-24, built with LLVM MinGW 23.1.4: 0 lost of 14,110,647. With the flag left out in one round of
// 1,000 the probe tells of the loss.
//
// `sleeps` sleeps 1 ms in each round, as probe 153's target does. Arguments: <seconds> <threads> [sleeps]

#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define ARM_THE_FLAG 0xE0000153u
#if defined(_M_ARM64)
#define STATUS_REGISTER Cpsr
#define STEP_FLAG 0x00200000u
#else
#define STATUS_REGISTER EFlags
#define STEP_FLAG 0x100u
#endif

// Each thread its own: MSVC's spelling is ignored by MinGW, and one shared by the threads tells of losses that are none.
#ifdef _MSC_VER
#define EACH_THREADS_OWN __declspec(thread)
#else
#define EACH_THREADS_OWN __thread
#endif
static EACH_THREADS_OWN volatile LONG stepped;
static volatile LONG64 rounds, lost;
static volatile LONG over;
static int sleeps;

static LONG CALLBACK on_exception(EXCEPTION_POINTERS* e)
{
    if (e->ExceptionRecord->ExceptionCode == ARM_THE_FLAG)
    {
        e->ContextRecord->STATUS_REGISTER |= STEP_FLAG;
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    if (e->ExceptionRecord->ExceptionCode == STATUS_SINGLE_STEP)
    {
        stepped = 1;
        e->ContextRecord->STATUS_REGISTER &= ~STEP_FLAG;
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    return EXCEPTION_CONTINUE_SEARCH;
}

static DWORD WINAPI run(void* unused)
{
    (void)unused;
    while (!over)
    {
        stepped = 0;
        RaiseException(ARM_THE_FLAG, 0, 0, NULL);
        for (volatile int i = 0; i < 100; i++) { }
        LONG64 round = InterlockedIncrement64(&rounds);
        if (!stepped)
        {
            if (InterlockedIncrement64(&lost) <= 20) printf("round %lld: LOST, thread %lu\n", round, GetCurrentThreadId());
        }
        if (sleeps) Sleep(1);
    }
    return 0;
}

int main(int argc, char** argv)
{
    if (argc < 3) { printf("<seconds> <threads> [sleeps]\n"); return 2; }
    int seconds = atoi(argv[1]), threads = atoi(argv[2]);
    sleeps = argc > 3 && strcmp(argv[3], "sleeps") == 0;
    HANDLE running[64];
    if (threads < 1 || threads > 64) return 2;
    AddVectoredExceptionHandler(1, on_exception);
    for (int i = 0; i < threads; i++) running[i] = CreateThread(NULL, 0, run, NULL, 0, NULL);
    Sleep((DWORD)seconds * 1000);
    over = 1;
    WaitForMultipleObjects((DWORD)threads, running, TRUE, 30000);
    printf("RESULT %d threads%s, %d s: %lld rounds, %lld lost\n", threads, sleeps ? " that sleep" : "", seconds, rounds, lost);
    return lost == 0 ? 0 : 1;
}
