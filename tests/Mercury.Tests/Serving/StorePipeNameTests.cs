// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO.Pipes;
using System.Text;
using SkyOmega.Mercury.Runtime.IO;
using Xunit;

namespace SkyOmega.Mercury.Tests.Serving;

/// <summary>
/// Where a store's attach socket is, whichever process serves the store (ADR-068 D3): for the process that makes it and
/// for its clients. In the store's directory on Linux and macOS, up to the longest path a socket's address holds and
/// refused beyond it; on Windows the pipe named by the store's full path.
/// </summary>
public sealed class StorePipeNameTests
{
    [Fact]
    public async Task OnLinuxAndMacOS_ItIsTheSocketInTheStore_UpToTheLongestPathASocketHolds()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows it is a pipe, named by the store's full path.");
        var ct = TestContext.Current.CancellationToken;
        // Measured on zbook (Linux), 2026-11-21: a socket path of 107 bytes is bound, and one of 108 refused. macOS
        // holds 104 bytes with the terminating zero. The bind below holds the number to the platform the test runs on.
        int longest = OperatingSystem.IsLinux() ? 107 : 103;
        var root = Directory.CreateTempSubdirectory("ms").FullName;
        try
        {
            // <root>/<store>/mercury.sock, with the store's name as long as makes the whole path that many bytes.
            var store = Path.Combine(root,
                new string('s', longest - Encoding.UTF8.GetByteCount(root) - "/".Length - "/mercury.sock".Length));
            Directory.CreateDirectory(store);

            var socket = MercuryPorts.StorePipeName(store);

            Assert.Equal(Path.Combine(store, "mercury.sock"), socket);
            Assert.Equal(longest, Encoding.UTF8.GetByteCount(socket));
            using var server = new PipeServer(socket, NoSession, welcomeMessage: "Welcome");
            server.Start();
            var welcome = new byte[7];
            await using (var client = new NamedPipeClientStream(".", socket, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await client.ConnectAsync(5000, ct);
                await client.ReadExactlyAsync(welcome, ct);
            }
            await server.StopAsync();
            Assert.Equal("Welcome"u8.ToArray(), welcome);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OnLinuxAndMacOS_OneByteMoreThanASocketHolds_IsRefusedWhereTheSocketIsMade_NamingThePath()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows it is a pipe, named by the store's full path.");
        int longest = OperatingSystem.IsLinux() ? 107 : 103;
        var root = Directory.CreateTempSubdirectory("ms").FullName;
        try
        {
            var store = Path.Combine(root,
                new string('s', longest + 1 - Encoding.UTF8.GetByteCount(root) - "/".Length - "/mercury.sock".Length));
            Directory.CreateDirectory(store);

            var socket = MercuryPorts.StorePipeName(store);

            // Still the socket in the store: there is no other place for it, in the temporary directory or elsewhere.
            Assert.Equal(Path.Combine(store, "mercury.sock"), socket);
            using var server = new PipeServer(socket, NoSession);
            var refused = Assert.Throws<ArgumentOutOfRangeException>(server.Start);
            Assert.Contains(socket, refused.Message);
            Assert.False(server.IsRunning);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OnLinuxAndMacOS_ARelativeStorePath_IsNamedByItsFullPath()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows it is a pipe, named by the store's full path.");

        Assert.Equal(Path.Combine(Path.GetFullPath("shared"), "mercury.sock"), MercuryPorts.StorePipeName("shared"));
    }

    /// <summary>By the store's name alone, two stores of one name in two directories shared a pipe, and an attach
    /// reached either (ADR-068 evidence 6).</summary>
    [Fact]
    public void OnWindows_ItIsThePipeOfTheStoresFullPath()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "On Linux and macOS it is a socket in the store's directory.");

        Assert.Equal(@"mercury-C:\x\kb", MercuryPorts.StorePipeName(@"C:\x\kb"));
        Assert.Equal(@"mercury-C:\y\kb", MercuryPorts.StorePipeName(@"C:\y\kb"));
    }

    [Fact]
    public void AStorePathWithATrailingSeparator_IsTheSameStore()
    {
        var store = Path.Combine(Path.GetTempPath(), "shared");

        Assert.Equal(MercuryPorts.StorePipeName(store), MercuryPorts.StorePipeName(store + Path.DirectorySeparatorChar));
    }

    private static ReplSession NoSession() => new(
        _ => throw new InvalidOperationException("no query in this test"),
        _ => throw new InvalidOperationException("no update in this test"),
        () => throw new InvalidOperationException("no statistics in this test"),
        () => []);
}
