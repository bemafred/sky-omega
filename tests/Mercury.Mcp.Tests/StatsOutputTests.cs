using SkyOmega.Mercury.Abstractions;
using SkyOmega.Mercury.Runtime;
using SkyOmega.Mercury.Storage;
using Xunit;

namespace SkyOmega.Mercury.Mcp.Tests;

/// <summary>
/// mercury_stats says two numbers (ADR-072 D5): the quads a query returns now, and the entries the store holds, which
/// a delete does not take away. It used to say the second under the word for the first, so a store whose quads were
/// deleted said it held them. The store here is a Graph store, where a delete retracts a fact whatever the clock
/// reads.
/// </summary>
public sealed class StatsOutputTests : IDisposable
{
    private readonly string _dir;
    private readonly QuadStorePool _pool;
    private readonly MercuryTools _tools;

    public StatsOutputTests()
    {
        var tempPath = TempPath.Test("mcp-stats-output");
        tempPath.MarkOwnership();
        _dir = tempPath;
        _pool = new QuadStorePool(Path.Combine(_dir, "store"), new QuadStorePoolOptions
        {
            StorageOptions = new StorageOptions
            {
                Profile = StoreProfile.Graph,
                IndexInitialSizeBytes = 64L << 20,
                AtomDataInitialSizeBytes = 64L << 20,
                AtomOffsetInitialCapacity = 64L << 10,
                AtomHashTableInitialCapacity = 64L << 10,
                MinimumFreeDiskSpace = 512L << 20
            },
            UseCrossProcessGate = true,
            MaxPooledStores = 4
        });
        _pool.EnsureActive("primary");
        _tools = new MercuryTools(_pool, new StorePathHolder(_dir));
    }

    public void Dispose()
    {
        _pool.Dispose();
        TempPath.SafeCleanup(_dir);
    }

    [Fact]
    public void Stats_SaysTheQuadsAQueryReturns_AndWhatIsHeldBesideThem()
    {
        Assert.StartsWith("OK", _tools.Update("INSERT DATA { <urn:stats:s> <urn:stats:p> \"kept\" , \"deleted\" }"));
        Assert.StartsWith("OK", _tools.Update("DELETE DATA { <urn:stats:s> <urn:stats:p> \"deleted\" }"));

        var lines = _tools.Stats().Split('\n', StringSplitOptions.TrimEntries);

        Assert.Contains("Profile: Graph", lines);
        Assert.Contains("Quads: 1 asserted now", lines);
        Assert.Contains("Held: 2 facts, the retracted ones too", lines);
    }
}
