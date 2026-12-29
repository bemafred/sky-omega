// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using SkyOmega.Mercury.Runtime.IO;
using SkyOmega.Mercury.Serving;

namespace SkyOmega.Mercury.Hosting;

/// <summary>
/// mercuryd's options (ADR-065 D1, D2, D4, D5): the store it serves, where it serves it, and whether it takes updates.
/// The store options are read by <see cref="StoreArguments"/>, as every tool reads them.
/// </summary>
/// <remarks>
/// <c>--iis</c> (ADR-069 D7): IIS's module for ASP.NET Core starts mercuryd, and gives it in its environment the port
/// to listen on and a token (<see cref="IisModule"/>). The module connects to 127.0.0.1.
/// </remarks>
public sealed class DaemonArguments
{
    private DaemonArguments()
    {
    }

    /// <summary>
    /// The store and where it is served: <c>--store</c> or <c>-d</c> (one of them is needed), <c>--profile</c>,
    /// <c>--listen</c>, <c>--name</c> and <c>--port</c>, <c>--certificate</c> and <c>--certificate-key</c>; and
    /// <c>--service-connect-timeout</c>.
    /// </summary>
    public StoreArguments Store { get; } = new(
        StoreOptions.Path | StoreOptions.Name | StoreOptions.Profile | StoreOptions.Listen | StoreOptions.Port |
        StoreOptions.EndpointName | StoreOptions.Certificate | StoreOptions.ServiceConnectTimeout);

    /// <summary><c>--iis</c>: IIS's module for ASP.NET Core, which started mercuryd. mercuryd listens where the module
    /// says and answers only what the module passes on. Null without the option.</summary>
    public IisModule? Iis { get; private set; }

    /// <summary>The hosts the HTTP endpoint listens on: those of <c>--listen</c>, and 127.0.0.1 under
    /// <c>--iis</c>.</summary>
    public IReadOnlyList<string> Hosts => Iis is null ? Store.Hosts : ["127.0.0.1"];

    /// <summary>The HTTP endpoint's port: that of <c>--port</c>, or mercuryd's own; under <c>--iis</c> the one IIS's
    /// module gave.</summary>
    public int Port { get; private set; }

    /// <summary><c>--read-only</c>: the HTTP endpoint takes no updates (D5).</summary>
    public bool ReadOnly { get; private set; }

    /// <summary><c>-h</c> or <c>--help</c>.</summary>
    public bool ShowHelp { get; private set; }

    /// <summary><c>-v</c> or <c>--version</c>.</summary>
    public bool ShowVersion { get; private set; }

    /// <summary>Why the options were refused, as the line or lines that follow <c>Error: </c>; null when they were
    /// not.</summary>
    public string? Error { get; private set; }

    /// <summary>Reads mercuryd's command line. The first option refused stops the reading.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="environment">The value of an environment variable, null when it is not set: the process's own
    /// when none is given. Read only under <c>--iis</c>.</param>
    public static DaemonArguments Read(string[] args, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var read = new DaemonArguments();
        var iis = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h" or "--help":
                    read.ShowHelp = true;
                    break;
                case "-v" or "--version":
                    read.ShowVersion = true;
                    break;
                case "--read-only":
                    read.ReadOnly = true;
                    break;
                case "--iis":
                    iis = true;
                    break;
                default:
                    switch (read.Store.Read(args, ref i))
                    {
                        case ArgumentRead.Read:
                            break;
                        case ArgumentRead.NotMine:
                            read.Error = $"Unknown option '{args[i]}'.{Environment.NewLine}Use --help for usage information.";
                            return read;
                        case ArgumentRead.LooksLikeSparql:
                            read.Error = $"{read.Store.Error}{Environment.NewLine}" +
                                         "mercuryd serves a store; query it at its endpoint, or over its attach socket.";
                            return read;
                        default:
                            read.Error = read.Store.Error;
                            return read;
                    }
                    break;
            }
        }

        if (read.ShowHelp || read.ShowVersion)
            return read;

        // One store per process, and a service that made a store nobody named would serve the wrong one (D2).
        if (read.Store.ResolvePath() is null)
        {
            read.Error = "mercuryd serves one store: name it with --store <name>, or give its directory with -d <path>." +
                         $"{Environment.NewLine}Use --help for usage information.";
            return read;
        }

        read.Port = read.Store.Port ?? MercuryPorts.Daemon;
        if (!iis)
            return read;

        if (read.Store.HostsGiven || read.Store.Port is not null)
        {
            read.Error = "With --iis mercuryd listens where IIS says: on 127.0.0.1, at the port IIS gives it. " +
                         "Leave out --listen and --port.";
            return read;
        }
        if (read.Store.CertificateGiven)
        {
            read.Error = "With --iis the site in IIS has the certificate, and IIS passes requests on to mercuryd on " +
                         "this machine alone. Leave out --certificate and --certificate-key.";
            return read;
        }
        var port = environment(IisModule.PortVariable);
        var token = environment(IisModule.TokenVariable);
        if (string.IsNullOrEmpty(port) || string.IsNullOrEmpty(token))
        {
            read.Error = "--iis is for a start by IIS's module for ASP.NET Core, which gives the port in " +
                         $"{IisModule.PortVariable} and its token in {IisModule.TokenVariable}: " +
                         $"{(string.IsNullOrEmpty(port) ? IisModule.PortVariable : IisModule.TokenVariable)} is not set.";
            return read;
        }
        if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var given) || given > 65535)
        {
            read.Error = $"{IisModule.PortVariable} is '{port}', which is not a port.";
            return read;
        }
        read.Port = given;
        read.Iis = new IisModule(token);
        return read;
    }
}
