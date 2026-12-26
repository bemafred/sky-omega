using System.IO;
using System.Linq;
using System.Text.Json;
using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Storage;
using Xunit;

namespace SkyOmega.Mercury.Tests.Storage;

/// <summary>
/// Tests for QuadStorePool flat-store auto-migration.
/// </summary>
[Collection(Infrastructure.CrossProcessStoreGateUsers.Name)] // its pools take slots of the gate
public class QuadStorePoolMigrationTests : IDisposable
{
    private readonly string _tempDir;
    private QuadStorePool? _pool;

    public QuadStorePoolMigrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pool-migrate-{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        _pool?.Dispose();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); }
            catch { }
        }
    }

    [Fact]
    public void Migration_DetectsFlatStoreAndMigrates()
    {
        // Create a flat QuadStore (old format)
        using (var store = new QuadStore(_tempDir))
        {
            store.AddCurrent("<http://ex/s>", "<http://ex/p>", "\"hello\"");
        }

        // Verify flat format exists
        Assert.True(File.Exists(Path.Combine(_tempDir, "gspo.tdb")));

        // Open as pool — should auto-migrate
        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);

        // Flat files should be gone from root
        Assert.False(File.Exists(Path.Combine(_tempDir, "gspo.tdb")));

        // pool.json should exist with "primary" mapping
        var poolJson = Path.Combine(_tempDir, "pool.json");
        Assert.True(File.Exists(poolJson));

        var json = File.ReadAllText(poolJson);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("primary", doc.RootElement.GetProperty("active").GetString());
        Assert.True(doc.RootElement.GetProperty("stores").TryGetProperty("primary", out _));

        // Data should be accessible via pool
        Assert.Equal("primary", _pool.ActiveName);
        var (count, _, _) = _pool.Active.GetStatistics();
        Assert.Equal(1, count);
    }

    [Fact]
    public void Migration_NoOpForAlreadyMigratedStore()
    {
        // Create pool format directly
        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);
        _pool.EnsureActive("primary").AddCurrent("<http://ex/s>", "<http://ex/p>", "\"test\"");
        _pool.Dispose();

        // Re-open — should not error (migration rehydrates from pool.json)
        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);
        var (count, _, _) = _pool.Active.GetStatistics();
        Assert.Equal(1, count);
    }

    [Fact]
    public void Migration_NoOpForEmptyDirectory()
    {
        Directory.CreateDirectory(_tempDir);

        // Open pool on empty directory — no migration needed
        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);

        // Should create "primary" on first access
        _pool.EnsureActive("primary").AddCurrent("<http://ex/s>", "<http://ex/p>", "\"test\"");
        var (count, _, _) = _pool.Active.GetStatistics();
        Assert.Equal(1, count);
    }

    [Fact]
    public void Migration_PreservesMultipleQuads()
    {
        // Create flat store with multiple quads
        using (var store = new QuadStore(_tempDir))
        {
            store.AddCurrent("<http://ex/s1>", "<http://ex/p>", "\"one\"");
            store.AddCurrent("<http://ex/s2>", "<http://ex/p>", "\"two\"");
            store.AddCurrent("<http://ex/s3>", "<http://ex/p>", "\"three\"");
        }

        // Migrate
        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);
        var (count, _, _) = _pool.Active.GetStatistics();
        Assert.Equal(3, count);
    }

    [Fact]
    public void Migration_KeepsTheTextsAndTheProfile()
    {
        // A flat store whose profile is not the default one
        using (var store = new QuadStore(_tempDir, null, null, new StorageOptions { Profile = StoreProfile.Graph }))
            store.AddCurrent("<http://ex/s>", "<http://ex/p>", "\"hello\"");

        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);

        // The atoms and the schema moved with the indexes: what was written is read, not only counted
        var result = SparqlEngine.Query(_pool.Active, "SELECT ?s ?o WHERE { ?s <http://ex/p> ?o }", TestContext.Current.CancellationToken);
        var row = Assert.Single(result.Rows!);
        Assert.Equal("<http://ex/s>", row["s"]);
        Assert.Equal("\"hello\"", row["o"]);
        Assert.Equal(StoreProfile.Graph, _pool.Active.Schema.Profile);

        // Nothing of the store is left beside the pool's own files
        Assert.Equal(["pool.json", "store.lock"], Directory.GetFiles(_tempDir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void AFlatStoreBesideAPool_DoesNotReplaceIt()
    {
        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);
        _pool.EnsureActive("primary").AddCurrent("<http://ex/s>", "<http://ex/p>", "\"the pool's\"");
        _pool.Dispose();
        // mercury-sparql up to 1.12.0 opened a pool's directory as a flat store, and left one there
        using (var stray = new QuadStore(_tempDir))
            stray.AddCurrent("<http://ex/s>", "<http://ex/p>", "\"the stray's\"");

        _pool = new QuadStorePool(_tempDir, QuadStorePoolOptions.ForTesting);

        var result = SparqlEngine.Query(_pool.Active, "SELECT ?o WHERE { ?s <http://ex/p> ?o }", TestContext.Current.CancellationToken);
        Assert.Equal("\"the pool's\"", Assert.Single(result.Rows!)["o"]);
    }
}
