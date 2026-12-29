// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime.IO;
using Xunit;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>mercuryd's options (ADR-065 D2, D4, D5): one store, named or given; where it listens; updates.</summary>
public sealed class DaemonArgumentsTests
{
    [Fact]
    public void TheStore_IsNamedOrGiven()
    {
        Assert.Equal(MercuryPaths.Store("shared"), DaemonArguments.Read(["--store", "shared"]).Store.ResolvePath());
        Assert.Equal("/srv/store", DaemonArguments.Read(["-d", "/srv/store"]).Store.ResolvePath());
    }

    [Fact]
    public void NoStore_IsRefused_SayingHowToNameOne()
    {
        var read = DaemonArguments.Read([]);

        Assert.Equal(
            "mercuryd serves one store: name it with --store <name>, or give its directory with -d <path>." +
            $"{Environment.NewLine}Use --help for usage information.",
            read.Error);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-v")]
    public void NoStore_IsNotRefused_ForHelpOrTheVersion(string option)
    {
        Assert.Null(DaemonArguments.Read([option]).Error);
    }

    [Fact]
    public void WhereItListens_AndThePort_AndTheProfile()
    {
        var read = DaemonArguments.Read(
            ["--store", "shared", "--listen", "100.67.254.98", "--listen", "elite.tail7f8646.ts.net", "-p", "4000", "--profile", "graph"]);

        Assert.Null(read.Error);
        Assert.Equal(["100.67.254.98", "elite.tail7f8646.ts.net"], read.Store.Hosts);
        Assert.Equal(4000, read.Store.Port);
        Assert.Equal(StoreProfile.Graph, read.Store.Profile);
    }

    [Fact]
    public void Updates_AreOn_UnlessReadOnly()
    {
        Assert.False(DaemonArguments.Read(["--store", "shared"]).ReadOnly);
        Assert.True(DaemonArguments.Read(["--store", "shared", "--read-only"]).ReadOnly);
    }

    // What IIS's module for ASP.NET Core gives the process it starts, in its environment
    private static string? FromIis(string variable) => variable switch
    {
        "ASPNETCORE_PORT" => "36198",
        "ASPNETCORE_TOKEN" => "0f8fad5b-d9cb-469f-a165-70867728950e",
        _ => null,
    };

    [Fact]
    public void UnderIis_ItListensWhereIisSays_AndAnswersOnlyWhatCarriesIisToken()
    {
        var read = DaemonArguments.Read(["--store", "shared", "--iis", "--name", "demo.example.org"], FromIis);

        Assert.Null(read.Error);
        Assert.Equal(["127.0.0.1"], read.Hosts);
        Assert.Equal(36198, read.Port);
        Assert.True(read.Iis!.PassedOn(header => header == "MS-ASPNETCORE-TOKEN" ? "0f8fad5b-d9cb-469f-a165-70867728950e" : null));
        Assert.False(read.Iis.PassedOn(header => header == "MS-ASPNETCORE-TOKEN" ? "0f8fad5b-d9cb-469f-a165-70867728950f" : null));
        Assert.False(read.Iis.PassedOn(header => null));
        Assert.Equal(["demo.example.org"], read.Store.Names);
    }

    [Fact]
    public void WithoutIis_WhatIisGivesIsNotRead()
    {
        // A variable left in the environment changes nothing: mercuryd is under IIS when it is told so
        var read = DaemonArguments.Read(["--store", "shared"], FromIis);

        Assert.Null(read.Error);
        Assert.Equal(["localhost"], read.Hosts);
        Assert.Equal(MercuryPorts.Daemon, read.Port);
        Assert.Null(read.Iis);
    }

    [Theory]
    [InlineData("--certificate")]
    [InlineData("--certificate-key")]
    public void UnderIis_ACertificateOfItsOwn_IsRefused(string option)
    {
        var read = DaemonArguments.Read(["--store", "shared", "--iis", option, "/etc/mercury/one.pem"], FromIis);

        Assert.Equal(
            "With --iis the site in IIS has the certificate, and IIS passes requests on to mercuryd on this machine alone. " +
            "Leave out --certificate and --certificate-key.",
            read.Error);
    }

    [Fact]
    public void ACertificateAndItsKey_AreTheStoresOptions()
    {
        var read = DaemonArguments.Read(["--store", "shared", "--certificate", "c.pem", "--certificate-key", "k.pem"]);

        Assert.Null(read.Error);
        Assert.Equal(("c.pem", "k.pem"), (read.Store.CertificateFile, read.Store.CertificateKeyFile));
    }

    [Theory]
    [InlineData("--listen", "localhost")]
    [InlineData("--port", "4000")]
    public void UnderIis_AnAddressOrAPortOfItsOwn_IsRefused(string option, string value)
    {
        var read = DaemonArguments.Read(["--store", "shared", "--iis", option, value], FromIis);

        Assert.Equal(
            "With --iis mercuryd listens where IIS says: on 127.0.0.1, at the port IIS gives it. Leave out --listen and --port.",
            read.Error);
    }

    [Theory]
    [InlineData(null, "0f8fad5b", "--iis is for a start by IIS's module for ASP.NET Core, which gives the port in ASPNETCORE_PORT and its token in ASPNETCORE_TOKEN: ASPNETCORE_PORT is not set.")]
    [InlineData("36198", null, "--iis is for a start by IIS's module for ASP.NET Core, which gives the port in ASPNETCORE_PORT and its token in ASPNETCORE_TOKEN: ASPNETCORE_TOKEN is not set.")]
    [InlineData("%ASPNETCORE_PORT%", "0f8fad5b", "ASPNETCORE_PORT is '%ASPNETCORE_PORT%', which is not a port.")]
    [InlineData("70000", "0f8fad5b", "ASPNETCORE_PORT is '70000', which is not a port.")]
    public void UnderIis_WithoutWhatIisGives_ItIsRefused_SayingWhatIsMissing(string? port, string? token, string said)
    {
        var read = DaemonArguments.Read(["--store", "shared", "--iis"],
            variable => variable switch { "ASPNETCORE_PORT" => port, "ASPNETCORE_TOKEN" => token, _ => null });

        Assert.Equal(said, read.Error);
    }

    [Fact]
    public void AnOptionOfAnotherTool_IsRefused()
    {
        var read = DaemonArguments.Read(["--store", "shared", "--enable-http-updates"]);

        Assert.Equal($"Unknown option '--enable-http-updates'.{Environment.NewLine}Use --help for usage information.", read.Error);
    }

    [Fact]
    public void AQueryWhereThePathGoes_IsRefused_SayingWhereQueriesGo()
    {
        var read = DaemonArguments.Read(["SELECT * WHERE { ?s ?p ?o }"]);

        Assert.Equal(
            $"'SELECT * WHERE {{ ?s ?p ?o }}' looks like a SPARQL query, not a store path.{Environment.NewLine}" +
            "mercuryd serves a store; query it at its endpoint, or over its attach socket.",
            read.Error);
    }
}
