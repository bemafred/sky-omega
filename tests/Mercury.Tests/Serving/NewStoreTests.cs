// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Storage;
using Xunit;

namespace SkyOmega.Mercury.Tests.Serving;

/// <summary>Whether a store given by its name exists, and the question before one that does not is made. That mercury
/// asks it is <c>AStoreGivenByItsNameTests</c>'.</summary>
public sealed class NewStoreTests : IDisposable
{
    private readonly TempPath _dir;

    public NewStoreTests()
    {
        _dir = TempPath.Test("new-store");
        _dir.MarkOwnership();
    }

    public void Dispose() => TempPath.SafeCleanup(_dir);

    [Theory]
    [InlineData("y\n", true)]
    [InlineData(" Yes \n", true)]
    [InlineData("n\n", false)]
    [InlineData("\n", false)] // Enter alone: the answer offered, no
    [InlineData("shared\n", false)]
    [InlineData("", false)] // Ctrl+D
    public void OnlyAYes_MakesTheStore_AndTheQuestionNamesTheStoreItsPlaceAndItsProfile(string typed, bool wanted)
    {
        using var output = new StringWriter();

        Assert.Equal(wanted, NewStore.IsWanted("shard", "/stores/shard", StoreProfile.Graph, new StringReader(typed), output));

        Assert.StartsWith($"There is no store 'shard' at /stores/shard.{Environment.NewLine}Make it, with the Graph profile? [y/N] ", output.ToString());
        Assert.Equal(!wanted, output.ToString().EndsWith($"No store was made. mercury --list names the stores there are.{Environment.NewLine}"));
    }

    [Fact]
    public void AStoreExists_OnceItIsMade_AndADirectoryAloneIsNone()
    {
        var pool = Path.Combine(_dir, "pool");
        Assert.False(QuadStorePool.Exists(pool));
        Directory.CreateDirectory(pool);
        Assert.False(QuadStorePool.Exists(pool));

        StoreSession.Open(pool, "mercury-test", "9.9.9", StorageOptions.ForTesting).Dispose();

        Assert.True(QuadStorePool.Exists(pool));
    }

    [Fact]
    public void TheList_NamesTheStores_AndWhichOfThemAProcessHolds_AndNoDirectoryThatIsNoStore()
    {
        StoreSession.Open(Path.Combine(_dir, "a"), "mercury-test", "9.9.9", StorageOptions.ForTesting).Dispose();
        StoreSession.Open(Path.Combine(_dir, "killed"), "mercury-test", "9.9.9", StorageOptions.ForTesting).Dispose();
        File.WriteAllText(Path.Combine(_dir, "killed", "store.lock"), "4711"); // left by a process that was killed
        Directory.CreateDirectory(Path.Combine(_dir, "left-empty"));
        using var held = StoreSession.Open(Path.Combine(_dir, "held"), "mercury-test", "9.9.9", StorageOptions.ForTesting);
        using var output = new StringWriter();

        NamedStores.Write(_dir, output);

        Assert.Equal([$"Stores in {_dir}:", "  a", "  held    in use", "  killed", ""], output.ToString().Split(Environment.NewLine));
    }

    [Theory]
    [InlineData("left-empty")]
    [InlineData("not-made")]
    public void TheList_OfADirectoryWithNoStores_SaysSo_AndMakesNothing(string name)
    {
        var directory = Path.Combine(_dir, name);
        if (name == "left-empty")
            Directory.CreateDirectory(directory);
        using var output = new StringWriter();

        NamedStores.Write(directory, output);

        Assert.Equal($"There are no stores in {directory}.{Environment.NewLine}", output.ToString());
        Assert.Equal(name == "left-empty", Directory.Exists(directory));
    }

    [Fact]
    public void AFlatStore_FromBeforePools_Exists()
    {
        var flat = Path.Combine(_dir, "flat");
        new QuadStore(flat, null, null, StorageOptions.ForTesting).Dispose();
        Assert.False(File.Exists(Path.Combine(flat, "pool.json")));

        Assert.True(QuadStorePool.Exists(flat));
    }
}
