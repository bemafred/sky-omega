#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
#:property PublishAot=false

// Probe 157 — can two diagnostics clients at once silence a .NET process for good, on Windows?
//
// Why: probe 156 on omega-windows had a runtime that answered no request for 60 s, while its server thread stood in
// ds_ipc_poll, waiting for a client. By the source (ds-ipc-pal-namedpipe.c, ds_ipc_listen, v10.0.16 and v11.0.1) the server
// creates the next pipe instance and then calls ConnectNamedPipe on it. A client that connects between the two calls makes
// that return ERROR_PIPE_CONNECTED, and then Windows does not signal the event. The runtime takes it for success and waits on
// the event. A client that waits for a free instance (WaitNamedPipe) is let in exactly when the instance is created.
//
// What: no DrHook, no debugger and no diagnostics library: raw pipe clients that each connect, ask for the process's info
// and read the answer, over and over. The target is this program again, asleep. Two ways, each with a new target:
// - "one after the other": two threads that take turns under a lock.
// - "at once": the same two threads without the lock.
//
// Hypothesis: at once, the target stops answering, with exactly one client connected and unanswered and the other unable to
// connect, and a third that asks later cannot connect either, also after both have left. In turn, it never does. Falsified by a silent target in the
// control, or by one with another pattern. A run at once that is never silent leaves it open.
//
// Arguments: [seconds for each way] (default 25). Windows only. Run from anywhere.

using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;

if (args is ["target"]) { Console.WriteLine("up"); Console.ReadLine(); return 0; }
if (!OperatingSystem.IsWindows()) { Console.WriteLine("Windows only: elsewhere the runtime listens on a socket"); return 0; }
int seconds = args.Length > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : 25;
Console.WriteLine($"platform: {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {Environment.ProcessorCount} cores");
int wrong = 0;
foreach (string rollForward in new[] { "Minor", "LatestMajor" })
foreach (bool inTurn in new[] { true, false })
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet") { start.ArgumentList.Add("exec"); start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]); }
    start.ArgumentList.Add("target");
    start.Environment["DOTNET_ROLL_FORWARD"] = rollForward;
    using Process target = Process.Start(start)!;
    target.StandardOutput.ReadLine();
    string runtime = target.Modules.Cast<ProcessModule>().First(m => m.ModuleName == "coreclr.dll").FileVersionInfo.ProductVersion!.Split(' ')[0].Replace(',', '.');

    var turn = new Lock();
    var stage = new string[2];
    var pipes = new NamedPipeClientStream[2];
    long answered = 0, over = 0;
    var ran = Stopwatch.StartNew();
    var clients = new Thread[2];
    for (int c = 0; c < 2; c++)
    {
        int me = c;
        clients[c] = new Thread(() =>
        {
            while (Volatile.Read(ref over) == 0)
            {
                if (inTurn) turn.Enter();
                try { Ask(target.Id, s => stage[me] = s, 1_000_000, p => pipes[me] = p); Interlocked.Increment(ref answered); }
                catch (Exception) when (Volatile.Read(ref over) != 0) { return; }
                finally { if (inTurn) turn.Exit(); }
            }
        }) { IsBackground = true };
        clients[c].Start();
    }
    long last = 0;
    var quiet = Stopwatch.StartNew();
    while (ran.Elapsed.TotalSeconds < seconds && quiet.Elapsed.TotalSeconds < 10)
    {
        Thread.Sleep(20);
        if (Interlocked.Read(ref answered) != last) { last = Interlocked.Read(ref answered); quiet.Restart(); }
    }
    bool silent = quiet.Elapsed.TotalSeconds >= 10;
    string third = "";
    if (silent)
    {
        string at = "";
        try { Ask(target.Id, s => at = s, 5_000, _ => { }); third = "; a third client was answered"; }
        catch (Exception ex) { third = $"; a third client: {at}, {ex.GetType().Name}"; }
    }
    string[] stood = [.. stage];
    Volatile.Write(ref over, 1);
    string after = "";
    if (silent)
    {
        // Both clients leave. Is the target there again for one that comes afterwards?
        foreach (NamedPipeClientStream pipe in pipes) pipe.Dispose();
        Thread.Sleep(1_000);
        string at = "";
        try { Ask(target.Id, s => at = s, 10_000, _ => { }); after = "; after they left, a client was answered"; }
        catch (Exception ex) { after = $"; after they left, a client: {at}, {ex.GetType().Name}"; }
    }
    string way = inTurn ? "in turn (control)" : "at once";
    Console.WriteLine($"RESULT .NET {runtime}, {way}: {last} answers in {ran.Elapsed.TotalSeconds:F0} s; {(silent ? $"then SILENT for 10 s, with the clients at: {string.Join(" | ", stood)}{third}{after}" : "never silent")}");
    if (silent && inTurn) wrong++;
    target.StandardInput.WriteLine();
    if (!target.WaitForExit(5_000)) { Console.WriteLine("  the target did not end by itself in 5 s; killed"); target.Kill(); target.WaitForExit(); }
    foreach (Thread client in clients) client.Join(3_000);
}
return wrong == 0 ? 0 : 1;

static void Ask(int pid, Action<string> at, int connectMs, Action<NamedPipeClientStream> made)
{
    at("connecting");
    using var pipe = new NamedPipeClientStream(".", $"dotnet-diagnostic-{pid}", PipeDirection.InOut, PipeOptions.Asynchronous);
    made(pipe);
    pipe.Connect(connectMs);
    at("connected, asking");
    // The magic, the length of 20, command set 4 (process), command 0 (its info), and two reserved bytes.
    pipe.Write([.. "DOTNET_IPC_V1\0"u8, 20, 0, 4, 0, 0, 0]);
    at("connected, waiting for the answer");
    byte[] header = new byte[20];
    pipe.ReadExactly(header);
    pipe.ReadExactly(new byte[BitConverter.ToUInt16(header, 14) - 20]);
    at("answered");
}
