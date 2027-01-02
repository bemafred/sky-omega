// QuadStorePool.cs
// Bounded pool of reusable QuadStore instances with named store support.
// No external dependencies, only BCL.
// .NET 10 / C# 14

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Canyala.Mercury.Abstractions;

namespace Canyala.Mercury.Storage;

/// <summary>
/// Bounded pool of reusable QuadStore instances with named store support.
/// Limits concurrent stores to prevent disk exhaustion. Thread-safe.
/// </summary>
/// <remarks>
/// <para>Use this pool in testing, SERVICE materialization, pruning workflows,
/// or any scenario where stores are created, switched, and destroyed.</para>
///
/// <para><strong>Two usage modes:</strong></para>
/// <list type="number">
/// <item><description><b>Anonymous pooling</b> via <see cref="Rent"/>/<see cref="Return"/>:
/// Temporary stores for transient operations (e.g., SERVICE clause materialization).</description></item>
/// <item><description><b>Named stores</b> via <see cref="this[string]"/> indexer:
/// Persistent stores with logical names (e.g., "primary", "secondary" for pruning).</description></item>
/// </list>
///
/// <para><strong>Directory structure:</strong></para>
/// <code>
/// {basePath}/
///   pool.json                 # Metadata: name->GUID mappings, active store, settings
///   stores/
///     0194a3f8c2e1a4b5c6d7e8f9.../  # "primary" maps here (full GUID v7)
///     0194a3f9b7d4e5f6a7b8c9d0.../  # "secondary" maps here
///   pooled/
///     0194c3d4e5f6a7b8c9d0e1f2.../  # Anonymous pooled stores
/// </code>
///
/// <para><strong>Pruning workflow example:</strong></para>
/// <code>
/// using var pool = new QuadStorePool("/data/my-kb");
/// LoadRdf(pool["primary"], sourceFile);  // Load data
/// // ... soft deletes accumulate ...
/// new PruningTransfer(pool["primary"], pool["secondary"]).Execute();
/// pool.Switch("primary", "secondary");   // Atomic swap
/// pool.Clear("secondary");               // Ready for next cycle
/// </code>
///
/// <para><strong>Cross-process coordination:</strong></para>
/// <para>
/// When <c>UseCrossProcessGate</c> is enabled, the pool coordinates with other processes
/// via <see cref="CrossProcessStoreGate"/>. This prevents disk exhaustion when multiple
/// test runner processes (e.g., NCrunch) create pools simultaneously.
/// </para>
/// </remarks>
public sealed class QuadStorePool : IDisposable
{
    /// <summary>
    /// Default fraction of available disk space to use as budget (33%).
    /// </summary>
    public const double DefaultDiskBudgetFraction = 0.33;

    // AtomStore hash bucket is 32 bytes (AtomId, Hash, Offset, Length — 4 × long).
    private const long HashBucketBytes = 32;
    // Bulk mode bumps the hash table to 256M buckets; mirrors HashAtomStore.BulkModeHashTableSize.
    private const long BulkModeHashTableCapacity = 1L << 28;

    private const string PoolJsonFileName = "pool.json";
    private const string StoresDirectoryName = "stores";
    private const string PooledDirectoryName = "pooled";

    // === Anonymous pool state (Rent/Return) ===
    private readonly ConcurrentBag<QuadStore> _available = new();
    private readonly List<(string path, QuadStore store)> _pooledStores = new();
    private readonly SemaphoreSlim _poolGate;
    private readonly int _capacity;
    private readonly object _poolLock = new();

    // === Named store state ===
    private readonly Dictionary<string, QuadStore> _namedStores = new();
    private readonly object _namedLock = new();
    private PoolMetadata _metadata;
    private string? _activeName;

    // === Common state ===
    private readonly string? _basePath;
    private bool _isTemporary;
    private readonly StorageOptions _storageOptions;
    private readonly bool _useCrossProcessGate;
    private readonly long _maxDiskBytes;
    private readonly IObservabilityListener? _observabilityListener;
    private readonly Canyala.Mercury.Diagnostics.ILogger? _logger;
    private int _globalSlotsHeld;
    private FileStream? _storeLock;
    private bool _disposed;

    #region Constructors

    /// <summary>
    /// Creates a temporary pool with bounded concurrency (legacy API).
    /// Stores are created in system temp directory and cleaned up on dispose.
    /// </summary>
    /// <param name="maxConcurrent">Maximum concurrent stores. Defaults to ProcessorCount.</param>
    /// <param name="purpose">Category for TempPath naming (e.g., "test", "service").</param>
    /// <param name="useCrossProcessGate">Enable cross-process coordination. Default: false.</param>
    public QuadStorePool(int maxConcurrent = 0, string purpose = "pooled", bool useCrossProcessGate = false)
        : this(null, DefaultDiskBudgetFraction, maxConcurrent, purpose, useCrossProcessGate)
    {
    }

    /// <summary>
    /// Creates a temporary pool with disk-budget-aware concurrency limiting (legacy API).
    /// </summary>
    /// <param name="storageOptions">Storage options including initial sizes.</param>
    /// <param name="diskBudgetFraction">Fraction of available disk space to use (0.0-1.0).</param>
    /// <param name="maxConcurrent">Maximum concurrent stores (0 = ProcessorCount).</param>
    /// <param name="purpose">Category for TempPath naming.</param>
    /// <param name="useCrossProcessGate">Enable cross-process coordination.</param>
    /// <param name="observabilityListener">Receives the pool's state events: its capacity decision now,
    /// and each <see cref="Rent"/> that waits for a store. Null for none.</param>
    public QuadStorePool(StorageOptions? storageOptions,
                         double diskBudgetFraction = DefaultDiskBudgetFraction,
                         int maxConcurrent = 0,
                         string purpose = "pooled",
                         bool useCrossProcessGate = false,
                         IObservabilityListener? observabilityListener = null)
    {
        if (diskBudgetFraction <= 0 || diskBudgetFraction > 1.0)
            throw new ArgumentOutOfRangeException(nameof(diskBudgetFraction),
                "Disk budget fraction must be between 0 (exclusive) and 1.0 (inclusive)");

        _storageOptions = storageOptions ?? StorageOptions.Default;
        _useCrossProcessGate = useCrossProcessGate;
        _observabilityListener = observabilityListener;
        _isTemporary = true;
        _basePath = null;
        _metadata = new PoolMetadata();

        // Create temp base path for this pool instance
        var tempPath = TempPath.Create(purpose, Guid.CreateVersion7().ToString("N"), unique: false);
        tempPath.EnsureClean();
        tempPath.MarkOwnership();
        _basePath = tempPath.FullPath;

        var concurrencyLimit = maxConcurrent > 0 ? maxConcurrent : Environment.ProcessorCount;
        var available = DiskSpaceGuard.GetAvailableSpace(_basePath);
        var perStoreEstimate = EstimateStoreSize(_storageOptions);
        // Unknown free space (or a zero-size estimate) leaves the disk budget out of the decision.
        var diskLimit = available < 0 || perStoreEstimate <= 0
            ? -1
            : (int)Math.Min(int.MaxValue, (long)(available * diskBudgetFraction) / perStoreEstimate);

        StorePoolCapacityBound bound;
        if (diskLimit < 0 || concurrencyLimit <= diskLimit)
        {
            _capacity = concurrencyLimit;
            bound = StorePoolCapacityBound.Concurrency;
        }
        else if (diskLimit >= 1)
        {
            _capacity = diskLimit;
            bound = StorePoolCapacityBound.DiskBudget;
        }
        else
        {
            _capacity = 1;
            bound = StorePoolCapacityBound.DiskBudgetFloor;
        }

        _poolGate = new SemaphoreSlim(_capacity, _capacity);
        _maxDiskBytes = (long)(available * diskBudgetFraction);

        _observabilityListener?.OnStorePoolCapacity(new StorePoolCapacityEvent(
            Timestamp: DateTimeOffset.UtcNow,
            PoolPath: _basePath,
            RequestedConcurrent: maxConcurrent,
            ConcurrencyLimit: concurrencyLimit,
            DiskLimit: diskLimit,
            Capacity: _capacity,
            Bound: bound,
            AvailableBytes: available,
            DiskBudgetFraction: diskBudgetFraction,
            PerStoreEstimateBytes: perStoreEstimate));
    }

    /// <summary>
    /// Creates a persistent pool at the specified base path with named store support.
    /// </summary>
    /// <param name="basePath">Base directory for the pool. Created if it doesn't exist.</param>
    /// <param name="options">Pool configuration options. Default: <see cref="QuadStorePoolOptions.Default"/>.</param>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="basePath"/> is null.</exception>
    public QuadStorePool(string basePath, QuadStorePoolOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(basePath);

        var opts = options ?? QuadStorePoolOptions.Default;
        _basePath = Path.GetFullPath(basePath);
        _isTemporary = false;
        _storageOptions = opts.StorageOptions;
        _useCrossProcessGate = opts.UseCrossProcessGate;
        _observabilityListener = opts.ObservabilityListener;
        _logger = opts.Logger;

        // Ensure directories exist
        Directory.CreateDirectory(_basePath);
        Directory.CreateDirectory(StoresPath);
        Directory.CreateDirectory(PooledPath);

        // Acquire exclusive store lock (prevents concurrent access from other processes)
        _storeLock = AcquireStoreLock(_basePath);

        // A flat QuadStore becomes the pool's primary store, moved while this process alone holds the directory
        MigrateFlatStore(_basePath);

        // Load or create metadata
        _metadata = PoolMetadata.Load(PoolJsonPath);
        _activeName = _metadata.Active;

        // The disk budget is the caller's, unlimited unless given (ADR-008), and enforced per store creation
        // (EnsureDiskBudget), not folded into the capacity. The free space is measured for the capacity event only.
        var available = DiskSpaceGuard.GetAvailableSpace(_basePath);
        _maxDiskBytes = opts.MaxDiskBytes;

        // Initialize pool gate
        _capacity = opts.MaxPooledStores > 0 ? opts.MaxPooledStores : 8;
        _poolGate = new SemaphoreSlim(_capacity, _capacity);

        _observabilityListener?.OnStorePoolCapacity(new StorePoolCapacityEvent(
            Timestamp: DateTimeOffset.UtcNow,
            PoolPath: _basePath,
            RequestedConcurrent: opts.MaxPooledStores,
            ConcurrencyLimit: _capacity,
            DiskLimit: -1,
            Capacity: _capacity,
            Bound: StorePoolCapacityBound.MaxPooledStores,
            AvailableBytes: available,
            DiskBudgetFraction: 0,
            PerStoreEstimateBytes: EstimateStoreSize(_storageOptions)));

        // Rehydrate named stores from metadata
        RehydrateNamedStores();
    }

    /// <summary>
    /// Creates a temporary pool for isolated testing or transient operations.
    /// The pool is created in the system temp directory with a unique path
    /// and automatically cleaned up on dispose.
    /// </summary>
    /// <param name="purpose">Descriptive name for the temp path (e.g., "unit-test", "prune").</param>
    /// <param name="options">Pool configuration options.</param>
    /// <returns>A new temporary pool.</returns>
    public static QuadStorePool CreateTemp(string? purpose = null, QuadStorePoolOptions? options = null)
    {
        var opts = options ?? QuadStorePoolOptions.Default;
        var category = purpose ?? "pool";
        var tempPath = TempPath.Create(category, Guid.CreateVersion7().ToString("N"), unique: false);
        tempPath.EnsureClean();
        tempPath.MarkOwnership();

        var pool = new QuadStorePool(tempPath.FullPath, opts);
        pool._isTemporary = true;
        return pool;
    }

    #endregion

    #region Named Store API

    /// <summary>
    /// Gets a named store by name.
    /// </summary>
    /// <param name="name">Logical name for the store (e.g., "primary", "secondary").</param>
    /// <returns>The QuadStore instance.</returns>
    /// <exception cref="ObjectDisposedException">Thrown if pool is disposed.</exception>
    /// <exception cref="KeyNotFoundException">Thrown if the store doesn't exist.</exception>
    public QuadStore this[string name]
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            lock (_namedLock)
            {
                if (_namedStores.TryGetValue(name, out var existing))
                    return existing;

                throw new KeyNotFoundException($"Store '{name}' does not exist. Use EnsureActive(\"{name}\") to create it.");
            }
        }
    }

    /// <summary>
    /// Gets the currently active store.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if no active store is set.</exception>
    public QuadStore Active
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var name = _activeName ?? throw new InvalidOperationException("No active store is set.");
            return this[name];
        }
    }

    /// <summary>
    /// Gets the name of the currently active store, or null if not set.
    /// </summary>
    public string? ActiveName => _activeName;

    /// <summary>
    /// Gets the names of all named stores.
    /// </summary>
    public IReadOnlyList<string> StoreNames
    {
        get
        {
            lock (_namedLock)
            {
                return _metadata.Stores.Keys.ToList();
            }
        }
    }

    /// <summary>
    /// Gets a named store, creating it if it doesn't exist.
    /// </summary>
    /// <param name="name">Logical name for the store (e.g., "primary", "secondary").</param>
    /// <returns>The QuadStore instance.</returns>
    /// <exception cref="ObjectDisposedException">Thrown if pool is disposed.</exception>
    /// <exception cref="InsufficientDiskSpaceException">Thrown if disk budget would be exceeded.</exception>
    public QuadStore GetOrCreate(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        lock (_namedLock)
        {
            if (_namedStores.TryGetValue(name, out var existing))
                return existing;

            var guid = Guid.CreateVersion7().ToString("N");
            var storePath = Path.Combine(StoresPath, guid);

            EnsureDiskBudget(storePath, "CreateNamedStore");

            Directory.CreateDirectory(storePath);
            var store = new QuadStore(storePath, _logger, null, _storageOptions);

            _namedStores[name] = store;
            _metadata.Stores[name] = guid;
            SaveMetadata();

            return store;
        }
    }

    /// <summary>
    /// Ensures a named store exists and is active. Creates the store if it doesn't exist.
    /// </summary>
    /// <param name="name">Logical name for the store (e.g., "primary").</param>
    /// <returns>The QuadStore instance.</returns>
    /// <exception cref="ObjectDisposedException">Thrown if pool is disposed.</exception>
    /// <exception cref="InsufficientDiskSpaceException">Thrown if disk budget would be exceeded.</exception>
    public QuadStore EnsureActive(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        lock (_namedLock)
        {
            var store = GetOrCreate(name);

            if (_activeName != name)
            {
                _activeName = name;
                _metadata.Active = name;
                SaveMetadata();
            }

            return store;
        }
    }

    /// <summary>
    /// Sets the active store by name.
    /// </summary>
    /// <param name="name">Name of the store to make active.</param>
    /// <exception cref="KeyNotFoundException">Thrown if the store doesn't exist.</exception>
    public void SetActive(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        lock (_namedLock)
        {
            if (!_metadata.Stores.ContainsKey(name))
                throw new KeyNotFoundException($"Store '{name}' does not exist.");

            _activeName = name;
            _metadata.Active = name;
            SaveMetadata();
        }
    }

    /// <summary>
    /// Atomically swaps the physical stores for two logical names.
    /// After this operation, accessing store "a" returns what was "b" and vice versa.
    /// </summary>
    /// <param name="a">First store name.</param>
    /// <param name="b">Second store name.</param>
    /// <remarks>
    /// <para>This is a metadata-only operation. The physical directories remain unchanged;
    /// only the name→GUID mappings are swapped in pool.json.</para>
    /// <para>Existing QuadStore references remain valid but will now be accessed via the
    /// swapped name. This is intentional for pruning workflows where you want
    /// <c>pool["primary"]</c> to return the freshly-pruned data.</para>
    /// </remarks>
    /// <exception cref="KeyNotFoundException">Thrown if either store doesn't exist.</exception>
    public void Switch(string a, string b)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(a);
        ArgumentException.ThrowIfNullOrWhiteSpace(b);

        if (a == b)
            return; // No-op

        lock (_namedLock)
        {
            // Verify both stores exist
            _ = this[a];
            _ = this[b];

            // Swap GUID mappings
            (_metadata.Stores[a], _metadata.Stores[b]) = (_metadata.Stores[b], _metadata.Stores[a]);

            // Swap in-memory references
            (_namedStores[a], _namedStores[b]) = (_namedStores[b], _namedStores[a]);

            SaveMetadata();
        }
    }

    /// <summary>
    /// Deletes a named store and its physical directory.
    /// </summary>
    /// <param name="name">Name of the store to delete.</param>
    /// <exception cref="InvalidOperationException">Thrown if attempting to delete the active store.</exception>
    /// <exception cref="KeyNotFoundException">Thrown if the store doesn't exist.</exception>
    public void Delete(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        lock (_namedLock)
        {
            if (!_metadata.Stores.TryGetValue(name, out var guid))
                throw new KeyNotFoundException($"Store '{name}' does not exist.");

            if (_activeName == name)
                throw new InvalidOperationException($"Cannot delete the active store '{name}'. Set a different store as active first.");

            // Dispose and remove from memory
            if (_namedStores.TryGetValue(name, out var store))
            {
                store.Dispose();
                _namedStores.Remove(name);
            }

            // Remove from metadata
            _metadata.Stores.Remove(name);
            SaveMetadata();

            // Delete physical directory
            var storePath = Path.Combine(StoresPath, guid);
            TempPath.SafeCleanup(storePath);
        }
    }

    /// <summary>
    /// Clears all data from a named store without deleting it.
    /// </summary>
    /// <param name="name">Name of the store to clear.</param>
    /// <exception cref="KeyNotFoundException">Thrown if the store doesn't exist.</exception>
    public void Clear(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var store = this[name];
        store.Clear();
    }

    #endregion

    #region Anonymous Pool API (Rent/Return)

    /// <summary>
    /// Rent a store from the pool. Waits, without a timeout, while every store is leased.
    /// Store is cleared before return - guaranteed empty.
    /// </summary>
    /// <remarks>
    /// A wait is a state change, so it is reported rather than bounded by a timeout: the
    /// observability listener gets <see cref="IObservabilityListener.OnStorePoolRentBlocked"/>
    /// when the wait begins and <see cref="IObservabilityListener.OnStorePoolRentResumed"/> when
    /// it ends. A blocked event with no resumed event is a lease waiting on a store that has not
    /// been returned; the capacity event at pool creation says why the capacity is what it is.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">Thrown if pool is disposed.</exception>
    /// <exception cref="TimeoutException">Thrown if cross-process gate acquisition times out.</exception>
    public QuadStore Rent()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_poolGate.Wait(0))
        {
            var threadId = Environment.CurrentManagedThreadId;
            var waitStarted = Stopwatch.GetTimestamp();
            _observabilityListener?.OnStorePoolRentBlocked(new StorePoolRentBlockedEvent(
                DateTimeOffset.UtcNow, _basePath!, _capacity, threadId));

            _poolGate.Wait();

            _observabilityListener?.OnStorePoolRentResumed(new StorePoolRentResumedEvent(
                DateTimeOffset.UtcNow, _basePath!, threadId, Stopwatch.GetElapsedTime(waitStarted)));
        }

        if (_available.TryTake(out var store))
        {
            store.Clear();
            return store;
        }

        // Create new pooled store
        if (_useCrossProcessGate)
        {
            if (!CrossProcessStoreGate.Instance.Acquire(TimeSpan.FromSeconds(60)))
            {
                _poolGate.Release();
                throw new TimeoutException(
                    $"Timed out waiting for cross-process store slot. " +
                    $"Max global stores: {CrossProcessStoreGate.Instance.MaxGlobalStores}. " +
                    $"This usually means too many test processes are running in parallel.");
            }

            Interlocked.Increment(ref _globalSlotsHeld);
        }

        try
        {
            lock (_poolLock)
            {
                var guid = Guid.CreateVersion7().ToString("N");
                var storePath = Path.Combine(PooledPath, guid);

                EnsureDiskBudget(storePath, "RentStore");

                Directory.CreateDirectory(storePath);
                var newStore = new QuadStore(storePath, _logger, null, _storageOptions);
                _pooledStores.Add((storePath, newStore));
                return newStore;
            }
        }
        catch
        {
            if (_useCrossProcessGate)
            {
                CrossProcessStoreGate.Instance.Release();
                Interlocked.Decrement(ref _globalSlotsHeld);
            }
            throw;
        }
    }

    /// <summary>
    /// Return a store to the pool for reuse.
    /// </summary>
    /// <param name="store">The store to return.</param>
    /// <remarks>
    /// The store is NOT cleared on return - clearing happens on next Rent().
    /// This amortizes the clear cost and allows inspection during debugging.
    /// </remarks>
    public void Return(QuadStore store)
    {
        if (_disposed)
            return;

        _available.Add(store);
        _poolGate.Release();
    }

    /// <summary>
    /// Rent with automatic return on dispose.
    /// </summary>
    /// <returns>A scoped lease that returns the store when disposed.</returns>
    public PooledStoreLease RentScoped() => new(this, Rent());

    /// <summary>
    /// Number of stores currently available in the pool.
    /// </summary>
    public int AvailableCount => _available.Count;

    /// <summary>
    /// Total number of pooled stores created (not including named stores).
    /// </summary>
    public int TotalCreated
    {
        get
        {
            lock (_poolLock)
            {
                return _pooledStores.Count;
            }
        }
    }

    /// <summary>
    /// Maximum number of concurrent pooled stores this pool allows: the capacity decided at
    /// creation, which can be below the requested maximum when the disk budget is smaller.
    /// </summary>
    public int MaxConcurrent => _capacity;

    /// <summary>
    /// Number of cross-process slots currently held by this pool.
    /// </summary>
    public int GlobalSlotsHeld => _globalSlotsHeld;

    #endregion

    #region Disk Management

    /// <summary>
    /// Gets the total disk usage of all stores (named + pooled) in bytes.
    /// </summary>
    public long TotalDiskUsage
    {
        get
        {
            if (_basePath == null)
                return 0;

            var total = 0L;

            // Named stores
            if (Directory.Exists(StoresPath))
            {
                foreach (var dir in Directory.GetDirectories(StoresPath))
                {
                    total += GetDirectorySize(dir);
                }
            }

            // Pooled stores
            if (Directory.Exists(PooledPath))
            {
                foreach (var dir in Directory.GetDirectories(PooledPath))
                {
                    total += GetDirectorySize(dir);
                }
            }

            return total;
        }
    }

    /// <summary>
    /// Gets the maximum disk space budget for this pool in bytes.
    /// </summary>
    public long MaxDiskBytes => _maxDiskBytes;

    /// <summary>
    /// Gets the base path for this pool, or null if temporary mode without persistence.
    /// </summary>
    public string? BasePath => _basePath;

    /// <summary>
    /// Gets whether this pool is temporary (will be cleaned up on dispose).
    /// </summary>
    public bool IsTemporary => _isTemporary;

    #endregion

    #region Dispose

    /// <summary>Close every store of the pool. A temporary pool's stores are deleted.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Drain available stores
        while (_available.TryTake(out _)) { }

        // Dispose named stores, after releasing _namedLock: a store's close waits for its reads in progress, and one of
        // them may wait on a SERVICE that this pool's own endpoint answers, through Active, which takes _namedLock
        // (ADR-066 D2, I5).
        QuadStore[] namedStores;
        lock (_namedLock)
        {
            namedStores = _namedStores.Values.ToArray();
            _namedStores.Clear();
        }
        foreach (var store in namedStores)
        {
            store.Dispose();
        }

        // Dispose pooled stores and cleanup paths
        lock (_poolLock)
        {
            foreach (var (path, store) in _pooledStores)
            {
                store.Dispose();
                if (_isTemporary)
                {
                    TempPath.SafeCleanup(path);
                }
            }
            _pooledStores.Clear();
        }

        // Release global slots
        if (_useCrossProcessGate)
        {
            var slotsToRelease = Interlocked.Exchange(ref _globalSlotsHeld, 0);
            for (int i = 0; i < slotsToRelease; i++)
            {
                CrossProcessStoreGate.Instance.Release();
            }
        }

        // Release store lock
        if (_storeLock != null)
        {
            _storeLock.Dispose();
            _storeLock = null;
            // Clean up lock file
            try { File.Delete(StoreLockPath); } catch { }
        }

        // Cleanup temporary base path
        if (_isTemporary && _basePath != null)
        {
            TempPath.SafeCleanup(_basePath);
        }

        _poolGate.Dispose();
    }

    #endregion

    #region Private Helpers

    private const string StoreLockFileName = "store.lock";

    private string StoresPath => Path.Combine(_basePath!, StoresDirectoryName);
    private string PooledPath => Path.Combine(_basePath!, PooledDirectoryName);
    private string PoolJsonPath => Path.Combine(_basePath!, PoolJsonFileName);
    private string StoreLockPath => Path.Combine(_basePath!, StoreLockFileName);

    private void SaveMetadata()
    {
        if (_basePath != null)
        {
            _metadata.Save(PoolJsonPath);
        }
    }

    private void RehydrateNamedStores()
    {
        // Open existing stores from metadata
        foreach (var (name, guid) in _metadata.Stores)
        {
            var storePath = Path.Combine(StoresPath, guid);
            if (Directory.Exists(storePath))
            {
                var store = new QuadStore(storePath, _logger, null, _storageOptions);
                _namedStores[name] = store;
            }
        }
    }

    /// <summary>
    /// Acquires an exclusive file lock on the store directory.
    /// Writes the current PID to the lock file so other processes can identify the owner.
    /// </summary>
    /// <exception cref="StoreInUseException">Thrown if another process holds the lock.</exception>
    private static FileStream AcquireStoreLock(string basePath)
    {
        var lockPath = Path.Combine(basePath, StoreLockFileName);

        // Read owner PID from existing lock file (best effort, for error message)
        int? ownerPid = null;
        try
        {
            if (File.Exists(lockPath))
            {
                var content = File.ReadAllText(lockPath).Trim();
                if (int.TryParse(content, out var pid))
                    ownerPid = pid;
            }
        }
        catch { }

        try
        {
            var stream = new FileStream(
                lockPath,
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);

            // Write our PID so other processes can report it
            var pidBytes = System.Text.Encoding.UTF8.GetBytes(
                Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            stream.Write(pidBytes);
            stream.Flush();

            return stream;
        }
        catch (IOException)
        {
            throw new StoreInUseException(basePath, ownerPid);
        }
    }

    private void EnsureDiskBudget(string path, string operation)
    {
        if (_maxDiskBytes <= 0 || _maxDiskBytes == long.MaxValue)
            return;

        var estimatedSize = EstimateStoreSize(_storageOptions);
        var currentUsage = TotalDiskUsage;
        var projectedUsage = currentUsage + estimatedSize;

        if (projectedUsage > _maxDiskBytes)
        {
            throw new InsufficientDiskSpaceException(
                path,
                estimatedSize,
                _maxDiskBytes - currentUsage,
                operation);
        }
    }

    private static long EstimateStoreSize(StorageOptions options)
    {
        // Same rule as QuadStore's atom-store sizing: ForceAtomHashCapacity suppresses the floor.
        var hashTableCapacity = options.BulkMode && !options.ForceAtomHashCapacity
            ? Math.Max(options.AtomHashTableInitialCapacity, BulkModeHashTableCapacity)
            : options.AtomHashTableInitialCapacity;

        return (options.IndexInitialSizeBytes * 4)
             + options.AtomDataInitialSizeBytes
             + (hashTableCapacity * HashBucketBytes)
             + (options.AtomOffsetInitialCapacity * sizeof(long));
    }

    /// <summary>
    /// Whether there is a store at <paramref name="basePath"/>: a pool, or a flat store from before pools, which an open
    /// migrates. A directory alone is none: an open makes a new store in it.
    /// </summary>
    public static bool Exists(string basePath) =>
        File.Exists(Path.Combine(basePath, PoolJsonFileName)) || File.Exists(Path.Combine(basePath, "gspo.tdb"));

    /// <summary>
    /// Whether a process holds the store at <paramref name="basePath"/>, as it was when asked. A lock file left by a
    /// process that was killed is held by none.
    /// </summary>
    /// <remarks>The store is not opened and its lock not taken. Reading a lock file that is not held shares it for that
    /// moment, as an open's own reading of the owner does.</remarks>
    public static bool IsInUse(string basePath)
    {
        try
        {
            using var _ = new FileStream(Path.Combine(basePath, StoreLockFileName), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Detects a flat QuadStore directory (gspo.tdb directly in basePath) and migrates
    /// to pool directory structure by moving files into stores/{guid}/.
    /// </summary>
    private static void MigrateFlatStore(string basePath)
    {
        // A directory with a pool.json is a pool. The files of a flat store beside it were left there by a tool that
        // opened the directory as one; to migrate them would replace the pool's metadata, and hide its stores.
        if (File.Exists(Path.Combine(basePath, PoolJsonFileName)) || !File.Exists(Path.Combine(basePath, "gspo.tdb")))
            return;

        // Generate a store slot GUID
        var guid = Guid.CreateVersion7().ToString("N");
        var storePath = Path.Combine(basePath, StoresDirectoryName, guid);
        Directory.CreateDirectory(storePath);

        // Move every file of the store: its indexes, its atoms, its trigrams, its log, its schema and its state
        foreach (var file in Directory.GetFiles(basePath))
        {
            var fileName = Path.GetFileName(file);
            if (fileName is "gspo.tdb" or "gpos.tdb" or "gosp.tdb" or "tgsp.tdb" or "wal.log"
                    or StoreSchema.FileName or StoreStateFile.FileName
                || fileName.StartsWith("atoms.", StringComparison.Ordinal)
                || fileName.StartsWith("trigram.", StringComparison.Ordinal))
                File.Move(file, Path.Combine(storePath, fileName));
        }

        // Create pool.json with "primary" → guid mapping
        var metadata = new PoolMetadata
        {
            Active = "primary",
            Stores = { ["primary"] = guid }
        };
        metadata.Save(Path.Combine(basePath, PoolJsonFileName));
    }

    private static long GetDirectorySize(string path)
    {
        if (!Directory.Exists(path))
            return 0;

        var total = 0L;
        foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return total;
    }

    #endregion
}

/// <summary>
/// RAII wrapper for pooled store - returns to pool on dispose.
/// </summary>
public readonly struct PooledStoreLease : IDisposable
{
    private readonly QuadStorePool _pool;

    /// <summary>
    /// The rented store.
    /// </summary>
    public QuadStore Store { get; }

    internal PooledStoreLease(QuadStorePool pool, QuadStore store)
    {
        _pool = pool;
        Store = store;
    }

    /// <summary>
    /// Returns the store to the pool.
    /// </summary>
    public void Dispose() => _pool.Return(Store);
}
