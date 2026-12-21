// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Reflection;
using System.Reflection.Emit;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Runtime.IO;
using SkyOmega.Mercury.Serving;
using Xunit;

namespace SkyOmega.Mercury.Tests.Serving;

/// <summary>What <c>mercury --attach</c> attaches to, by the target named or the store given (ADR-068 D3), and the
/// client's answer when nothing is there; the version line.</summary>
public sealed class AttachAndVersionTests
{
    [Theory]
    [InlineData("mcp")]
    [InlineData("MCP")]
    public void Mcp_IsTheServerOfTheDefaultStore_OnTheStoresPipe(string target)
    {
        var defaultStore = MercuryPaths.Store("mcp");

        var attached = AttachTarget.Named(target);

        Assert.Equal($"the server of {defaultStore}", attached.Description);
        Assert.Equal(MercuryPorts.StorePipeName(defaultStore), attached.PipeName);
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("cli")]
    public void AnyOtherName_IsTheServerOfTheStoreOfThatName(string name)
    {
        var store = MercuryPaths.Store(name);

        var attached = AttachTarget.Named(name);

        Assert.Equal($"the server of {store}", attached.Description);
        Assert.Equal(MercuryPorts.StorePipeName(store), attached.PipeName);
    }

    [Fact]
    public void APipesFullName_IsThatPipe()
    {
        var pipe = MercuryPorts.StorePipeName(Path.Combine(Path.GetTempPath(), "shared"));

        var attached = AttachTarget.Named(pipe);

        Assert.Equal(pipe, attached.Description);
        Assert.Equal(pipe, attached.PipeName);
    }

    [Fact]
    public void AStore_IsAttachedToByItsServer_OnTheStoresPipe_WhicheverToolServesIt()
    {
        var store = Path.Combine(Path.GetTempPath(), "shared");

        var attached = AttachTarget.ServerOf(store + Path.DirectorySeparatorChar);

        Assert.Equal($"the server of {store}", attached.Description);
        Assert.Equal(MercuryPorts.StorePipeName(store), attached.PipeName);
    }

    [Fact]
    public async Task Attach_NothingThere_SaysSo_AndExitsWith1()
    {
        var name = $"mt-{Guid.NewGuid():N}"[..16];
        var store = MercuryPaths.Store(name);
        using var output = new StringWriter();

        int exitCode = await AttachClient.RunToExitCodeAsync(AttachTarget.Named(name), output);

        Assert.Equal(1, exitCode);
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal($"Attaching to the server of {store} via pipe '{MercuryPorts.StorePipeName(store)}'...", lines[0]);
        Assert.StartsWith("Error: ", lines[^1]);
    }

    [Fact]
    public void ToolVersion_IsTheInformationalVersion()
    {
        var assembly = typeof(ToolVersion).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        Assert.Equal(version, ToolVersion.Of(assembly));
        Assert.Equal($"mercury {version}", ToolVersion.Line("mercury", assembly));
    }

    [Fact]
    public void ToolVersion_None_IsUnknown()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("no-version"), AssemblyBuilderAccess.Run);

        Assert.Equal("unknown", ToolVersion.Of(assembly));
    }
}
