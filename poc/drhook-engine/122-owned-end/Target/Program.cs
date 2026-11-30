// Probe 122's target (ADR-016 6.2, 6.3): a program DrHook launched, ended by drhook_stop's exit request or by
// drhook_kill. Probe 112's target, made into a project and shaped for a launch: no wait for a debugger to attach (the
// launch holds it before main), and every kind floods through one function, whose line marked FLOOD_HERE is the
// probe's breakpoint.
//
// It appends what happened to the marker file, one word per line, so the probe can tell which part of its shutdown
// ran. It never breaks into a debugger. Whatever happens, it returns within 60 s of starting, unless a debugger holds
// it stopped: at the cap it writes "cap" and returns.
//
// The flood is probe 100's: a thread starts and joins one empty thread after another, so the debugger is always
// dispatching CreateThread and ExitThread events, and reading this program's memory to do it.
//
// drhook_stop's request is SIGTERM on Linux and macOS and CTRL+BREAK on Windows, which .NET reports as SIGQUIT
// (ADR-016 6.4). Each kind's handler is on the one this platform gets.
//
// Arguments: <kind> <marker file>. Kinds:
//   handler   a handler cancels the request's default and the flood; the program joins the flood and returns 0.
//             Marker: "signal", then "cancelled".
//   default   no handler of its own: the runtime's default handling of the request. A ProcessExit handler writes
//             "process-exit" if it runs.
//   host      a Generic Host whose BackgroundService floods; the request reaches the host's console lifetime, which
//             stops the host. Marker: "stopping", "service-stopped", "host-stopped". The content root is this
//             program's own directory, not the working directory, so the host's configuration watch covers only it.
//   refuses   a handler cancels the request's default and writes "signal", and the flood goes on to the cap.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var started = Stopwatch.StartNew();
TimeSpan cap = TimeSpan.FromSeconds(60);
string kind = args[0];
string marker = args[1];
PosixSignal request = OperatingSystem.IsWindows() ? PosixSignal.SIGQUIT : PosixSignal.SIGTERM;

switch (kind)
{
    case "handler":
    {
        using var cancelled = new ManualResetEventSlim(false);
        using PosixSignalRegistration registration = PosixSignalRegistration.Create(request, context =>
        {
            context.Cancel = true;
            Mark("signal");
            cancelled.Set();
        });
        Thread flood = StartFlood(() => cancelled.IsSet);
        cancelled.Wait(Remaining());
        flood.Join();
        Mark(cancelled.IsSet ? "cancelled" : "cap");
        return 0;
    }

    case "default":
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Mark("process-exit");
        StartFlood(static () => false).Join();
        Mark("cap");
        return 0;
    }

    case "refuses":
    {
        using PosixSignalRegistration registration = PosixSignalRegistration.Create(request, context =>
        {
            context.Cancel = true;
            Mark("signal");
        });
        StartFlood(static () => false).Join();
        Mark("cap");
        return 0;
    }

    case "host":
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new Flooding(StartFlood, Mark));
        builder.Services.AddHostedService<FloodService>();
        using IHost host = builder.Build();
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() => Mark("stopping"));
        host.Run();
        Mark("host-stopped");
        return 0;
    }

    default:
        Console.Error.WriteLine($"unknown kind: {kind}");
        return 2;
}

void Mark(string word)
{
    lock (started) File.AppendAllText(marker, word + "\n");
}

TimeSpan Remaining()
{
    TimeSpan left = cap - started.Elapsed;
    return left > TimeSpan.Zero ? left : TimeSpan.Zero;
}

Thread StartFlood(Func<bool> stop)
{
    var flooder = new Thread(() =>
    {
        while (!stop() && started.Elapsed < cap)
        {
            Thread t = new(static () => { });
            t.Start(); // FLOOD_HERE
            t.Join();
        }
    }) { IsBackground = true, Name = "flood" };
    flooder.Start();
    return flooder;
}

sealed record Flooding(Func<Func<bool>, Thread> Start, Action<string> Mark);

// Floods until the host stops it; at the cap the flood ends and the service asks the host to stop, so the program
// always ends.
sealed class FloodService(Flooding flooding, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Thread flooder = flooding.Start(() => stoppingToken.IsCancellationRequested);
        var done = new TaskCompletionSource();
        new Thread(() => { flooder.Join(); if (!stoppingToken.IsCancellationRequested) { flooding.Mark("cap"); lifetime.StopApplication(); } })
            { IsBackground = true, Name = "cap" }.Start();
        stoppingToken.Register(() =>
        {
            flooder.Join();
            flooding.Mark("service-stopped");
            done.TrySetResult();
        });
        return done.Task;
    }
}
