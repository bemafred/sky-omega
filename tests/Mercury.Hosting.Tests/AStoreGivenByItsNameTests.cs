// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Storage;
using Xunit;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>
/// <c>mercury --store</c> with the name of a store that does not exist, and of one that a server holds, each run as a
/// process with its input redirected, as in a script: nobody is there to ask. The question a user is asked is
/// <c>NewStoreTests</c>'.
/// </summary>
/// <remarks>The stores' directory is the test's own. On Windows it is the user's, so a store by its name is not the
/// test's there.</remarks>
public sealed class AStoreGivenByItsNameTests : IDisposable
{
    private readonly ServedStoresDirectory _dir = new();
    private readonly string _name = $"s{Guid.NewGuid():N}"[..9];
    private readonly string _home;
    private readonly IReadOnlyDictionary<string, string> _environment;

    public AStoreGivenByItsNameTests()
    {
        _home = Path.Combine(_dir.FullPath, "home");
        _environment = new Dictionary<string, string>
        {
            // The stores' directory is under HOME on macOS, and under XDG_DATA_HOME on Linux (MercuryPaths.Store).
            [OperatingSystem.IsMacOS() ? "HOME" : "XDG_DATA_HOME"] = _home,
            ["TMPDIR"] = Directory.CreateDirectory(Path.Combine(_dir.FullPath, "tmp")).FullName,
        };
    }

    public void Dispose() => _dir.Dispose();

    private string Store => OperatingSystem.IsMacOS()
        ? Path.Combine(_home, "Library", "SkyOmega", "stores", _name)
        : Path.Combine(_home, "SkyOmega", "stores", _name);

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // left by a version that made a store's directory to attach to it
    public async Task ThatDoesNotExist_WithNobodyToAsk_IsRefused_AndNothingIsMade(bool itsDirectoryIsThere)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;
        if (itsDirectoryIsThere)
            Directory.CreateDirectory(Store);

        using var mercury = MercuryCli.Start(_environment, "--store", _name, "--no-http");

        Assert.Equal(1, await mercury.Ended(ct));
        Assert.Equal($"Error: There is no store '{_name}' at {Store}.{Environment.NewLine}" +
                     "With --create it is made, with the Cognitive profile. mercury --list names the stores there are.", mercury.Errors);
        Assert.Equal(itsDirectoryIsThere, Directory.Exists(Store));
        Assert.False(itsDirectoryIsThere && Directory.EnumerateFileSystemEntries(Store).Any());
    }

    [Fact]
    public async Task WithCreate_IsMade_AndIsOpenedWithoutItFromThenOn()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;

        using var making = MercuryCli.Start(_environment, "--store", _name, "--create", "--no-http");
        making.Type("INSERT DATA { <urn:s> <urn:p> \"kept\" }");
        making.EndInput();
        Assert.Equal(0, await making.Ended(ct));
        Assert.True(QuadStorePool.Exists(Store));

        using var opening = MercuryCli.Start(_environment, "--store", _name, "--no-http");
        opening.Type("SELECT ?o WHERE { <urn:s> <urn:p> ?o }");
        opening.EndInput();
        Assert.Equal(0, await opening.Ended(ct));
        Assert.Contains("\"kept\"", opening.Output);
    }

    [Fact]
    public async Task ALinkInTheStoresDirectory_GivesAStoreElsewhereAName()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;
        var elsewhere = Path.Combine(_dir.FullPath, "elsewhere");
        using var mercuryd = (await Mercuryd.Serve(_environment, port => ["-d", elsewhere, "-p", port.ToString()], ct)).Mercuryd;
        Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
        Directory.CreateSymbolicLink(Store, elsewhere);

        using var list = MercuryCli.Start(_environment, "--list");
        Assert.Equal(0, await list.Ended(ct));
        using var attached = MercuryCli.Start(_environment, "--attach", _name);
        await attached.WhenSaid("Connected to mercuryd", ct);
        attached.EndInput();

        Assert.Equal(0, await attached.Ended(ct));
        Assert.Contains($"Connected to mercuryd (store: {elsewhere})", attached.Output);
        Assert.EndsWith($"  {_name}  in use", list.Output);
    }

    [Theory]
    [InlineData("--store <name>")]
    [InlineData("-d <path>")]
    public async Task ThatAServerHolds_IsSaidInUse_WithTheAttachThatReachesTheServer(string form)
    {
        bool byName = form.Contains("<name>");
        Assert.SkipWhen(byName && OperatingSystem.IsWindows(), "The stores' directory on Windows is the user's.");
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_dir.FullPath, _name);
        string[] given = [.. form.Split(' ').Select(arg => arg switch { "<name>" => _name, "<path>" => path, _ => arg })];
        using var mercuryd = (await Mercuryd.Serve(_environment, port => [.. given, "-p", port.ToString()], ct)).Mercuryd;

        if (byName)
        {
            using var list = MercuryCli.Start(_environment, "--list");
            Assert.Equal(0, await list.Ended(ct));
            Assert.Equal($"Stores in {Path.GetDirectoryName(Store)}:{Environment.NewLine}  {_name}  in use", list.Output);
        }

        using var refused = MercuryCli.Start(_environment, [.. given, "--no-http"]);

        Assert.Equal(1, await refused.Ended(ct));
        Assert.StartsWith("Error: Store is in use by another process", refused.Errors);
        const string says = "attach to it: mercury ";
        var hint = Assert.Single(refused.Errors.Split(Environment.NewLine), line => line.Contains(says));
        // What it says to type reaches the server.
        using var attached = MercuryCli.Start(_environment, hint[(hint.IndexOf(says, StringComparison.Ordinal) + says.Length)..].Split(' '));
        await attached.WhenSaid("Connected to mercuryd", ct);
        attached.EndInput();
        Assert.Equal(0, await attached.Ended(ct));
    }
}
