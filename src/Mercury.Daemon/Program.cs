// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Systemd;
using SkyOmega.Mercury;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Hosting;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Runtime.IO;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Storage;

// The host of mercuryd (ADR-065 D1): its words, and the Windows service support. Its options, opening the store, the
// HTTP endpoint, the attach socket and the stop handling are in Mercury.Serving and Mercury.Hosting (D11).

var options = DaemonArguments.Read(args);
if (options.Error is { } error)
{
    Console.Error.WriteLine($"Error: {error}");
    return 1;
}

if (options.ShowVersion)
{
    Console.WriteLine(ToolVersion.Line("mercuryd", typeof(Program).Assembly));
    return 0;
}

if (options.ShowHelp)
{
    Console.WriteLine($"""
        mercuryd: one Mercury store, served until it is stopped

        Usage: mercuryd --store <name> [options]
               mercuryd -d <path> [options]

        Options:
          --store <name>         The store of that name under the stores' directory (below)
          -d, --data <path>      The store's directory
          --profile <profile>    The profile of a store that is made: Cognitive (default), Graph,
                                 Reference or Minimal. A store that exists keeps its own.
          --listen <host>        An address to listen on: a name, an IP address, or + or * for
                                 every network. Give it once for each address. Default: localhost.
          --name <host>          A name the endpoint answers to beside the addresses it listens
                                 on: the name of what stands in front of it, a site in a web
                                 server or an ingress. Give it once for each name.
          -p, --port <port>      The HTTP port (default: {MercuryPorts.Daemon}); 0 for a port the system
                                 chooses, which mercuryd says when it has started
          --certificate <file>   Serve HTTPS, and no HTTP, with the certificate in this PEM file;
                                 the authority's intermediate certificates follow it in the file
          --certificate-key <file>
                                 The certificate's key, in a PEM file, under no passphrase. A
                                 renewed certificate takes effect when mercuryd is started again.
          --read-only            Take no updates over HTTP
          --iis                  Started by IIS's module for ASP.NET Core: listen on 127.0.0.1
                                 at the port IIS gives, and answer only what IIS passes on.
                                 Not with --listen, --port or --certificate. Give the site's
                                 name with --name.
          --service-connect-timeout <seconds>
                                 How long a SERVICE call waits to connect to its endpoint (default: 5)
          -v, --version          Show version information
          -h, --help             Show this help message

        Serves:
          SPARQL at http://<host>:<port>/sparql, and updates at /sparql/update. A request is
          answered when its Host names an address mercuryd listens on, or a --name; under
          + and * every name is.
          The REPL at the attach socket <store>/mercury.sock (mercury-<full path of the store> on Windows):
          mercury --attach --store <name>, or -d <path>

        There is no authentication: whoever reaches an address it listens on may query the
        store and update it. Listen only on a network where everybody may, such as
        a VPN's. + and * listen on every network the machine has, the local one included.

        SERVICE: a query's SERVICE makes mercuryd send it to any address this machine can
        reach, services that listen only on localhost included; a failure says at most
        4 KiB of what such a service answers.

        Stores:
          macOS     ~/Library/SkyOmega/stores/<name>/
          Linux     $XDG_DATA_HOME/SkyOmega/stores/<name>/ (unset: ~/.local/share/SkyOmega/stores/<name>/)
          Windows   %LOCALAPPDATA%\SkyOmega\stores\<name>\

        A store has one process: stop mercuryd before mercury opens its store to load,
        rebuild or convert.

        Stop: SIGTERM or SIGINT, the service's stop on Windows, or IIS's stop. The requests in progress
        finish, then the store is closed, and mercuryd exits 0. It exits 1 when it cannot
        start: the store, an address or the attach socket.

        Log:
          mercury.log in the store's directory: each start and stop, where it listens, and every
          warning and error. Standard error goes to the service manager's log.
        """);
    return 0;
}

// A SERVICE call's connect timeout is one for the process, set before the store opens (ADR-066 D5)
if (options.Store.ServiceConnectTimeout is { } serviceConnectTimeout)
    SparqlEngine.ServiceConnectTimeout = serviceConnectTimeout;

// The certificate is read before the store opens: with files that cannot serve HTTPS nothing is started (ADR-070 D9)
EndpointCertificate? certificate;
try
{
    certificate = options.Store.ReadCertificate();
}
catch (IOException unservable)
{
    Console.Error.WriteLine($"Error: {unservable.Message}");
    return 1;
}

// Held until the tool has stopped: on Windows its key is in the user's key store meanwhile (ADR-070 Q7)
using var heldCertificate = certificate;

var storePath = options.Store.ResolvePath()!;
var version = ToolVersion.Of(typeof(Program).Assembly);
// The .NET it runs on, and from where: a patch of .NET is most often a security fix, which a service has only once it
// is started again, and on Linux the distro's .NET is not the one to run on (the Linux .NET runbook).
var runtime = $"{RuntimeInformation.FrameworkDescription} at {Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory())}";

Console.Error.WriteLine($"mercuryd {version} starting, process {Environment.ProcessId}");
Console.Error.WriteLine($"  Runtime: {runtime}");
Console.Error.WriteLine($"  Store:   {Path.GetFullPath(storePath)}");
Console.Error.WriteLine($"  Log:     {StoreSession.LogPathFor(storePath)}");

StoreSession session;
try
{
    session = StoreSession.Open(storePath, "mercuryd", version,
        new StorageOptions { Profile = options.Store.Profile ?? StoreProfile.Cognitive });
}
catch (StoreInUseException ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    Console.Error.WriteLine("A store is served by one process. Stop the process that holds it, or serve another store.");
    return 1;
}
catch (Exception ex)
{
    // The service manager restarts a process that exits with a code other than 0 (D3): an exception let out of Main
    // would end it too, by abort, with a core dump where those are kept.
    Console.Error.WriteLine($"Error: The store cannot be opened: {ex.Message}");
    return 1;
}
if (session.LogWarning is { } logWarning)
    Console.Error.WriteLine(logWarning);
Console.Error.WriteLine($"  Profile: {session.Pool.Active.Schema.Profile}");
Console.Error.WriteLine($"  Updates: {(options.ReadOnly ? "off (--read-only)" : "on")}");
if (options.Iis is not null)
    Console.Error.WriteLine("  IIS:     on the port IIS gave; only what IIS passes on is answered");

var builder = StoreHost.CreateBuilder(session);
builder.Services.AddWindowsService(service => service.ServiceName = "mercuryd");
// A systemd unit of Type=notify (Q6): systemd counts mercuryd started once its endpoints serve, and its stop begun when
// it stops. Under no systemd this does nothing.
builder.Services.AddSystemd();
builder.AddStoreEndpoints(new StoreEndpointOptions
{
    Hosts = options.Hosts,
    Names = options.Store.Names,
    Port = options.Port,
    Certificate = certificate,
    PassedOn = options.Iis is { } iis ? iis.PassedOn : null,
    EnableUpdates = !options.ReadOnly,
    PipeName = MercuryPorts.StorePipeName(session.Path),
    PipeWelcome = $"Connected to mercuryd (store: {session.Path})",
    PipePrompt = "mercuryd> ",
});

var host = builder.Build();
// The status that systemctl status shows, from now until mercuryd ends: its version and the .NET it runs on.
host.Services.GetService<ISystemdNotifier>()?.Notify(new ServiceState($"STATUS=mercuryd {version} on {runtime}"));
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
lifetime.ApplicationStarted.Register(() => Console.Error.WriteLine("Ready."));
lifetime.ApplicationStopping.Register(() =>
    Console.Error.WriteLine("Stopping: the requests in progress finish, then the store is closed."));

var exitCode = await StoreHost.RunAsync(host, session);
Console.Error.WriteLine("mercuryd stopped.");
return exitCode;
