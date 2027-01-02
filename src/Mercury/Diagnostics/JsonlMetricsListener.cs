using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using Canyala.Mercury.Abstractions;

namespace Canyala.Mercury.Diagnostics;

/// <summary>
/// Emits Mercury observability events as one JSON object per line. Implements the
/// <see cref="IObservabilityListener"/> umbrella (ADR-035 Decision 1) plus the legacy
/// <see cref="IQueryMetricsListener"/> / <see cref="IRebuildMetricsListener"/> surfaces
/// for back-compat. Every record carries <c>schema_version</c> (Decision 4) and
/// <c>kind</c> (event vs state).
/// </summary>
/// <remarks>
/// <para>
/// Thread-safe via a coarse lock around each record. Listeners may be invoked on producer
/// threads — the lock ensures JSONL records never interleave.
/// </para>
/// <para>
/// Periodic state-emission timer (Decision 5): when a non-zero <c>stateEmissionInterval</c>
/// is supplied, a background <see cref="System.Threading.Timer"/> fires every interval and
/// invokes registered <see cref="StateProducer"/> callbacks. Producers emit through the
/// listener's normal record paths.
/// </para>
/// <para>
/// Schema version is the contract with downstream JSONL consumers (<c>jq</c>, Grafana, etc).
/// Increment <see cref="SchemaVersion"/> only with a documented migration note.
/// </para>
/// </remarks>
public sealed class JsonlMetricsListener : IObservabilityListener, IQueryMetricsListener, IRebuildMetricsListener, IDisposable
{
    /// <summary>Current JSONL record schema version. Bump only with documented migration.</summary>
    public const string SchemaVersion = "1";

    private readonly StreamWriter _writer;
    private readonly bool _ownsWriter;
    private readonly object _gate = new();
    private readonly List<StateProducer> _stateProducers = new();
    private readonly Timer? _stateTimer;
    private readonly Timer? _flushTimer;
    private bool _disposed;

    /// <summary>Default flush-tick interval (ADR-043 Part 1). 5 seconds bounds the worst-case
    /// JSONL tail-to-real-time staleness on shared-disk configurations to ~5 s + page-cache
    /// writeback latency, regardless of workload-side mmap I/O queue pressure.</summary>
    public static readonly TimeSpan DefaultFlushInterval = TimeSpan.FromSeconds(5);

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = false };

    /// <summary>Producer callback invoked on each state-emission tick.</summary>
    public delegate void StateProducer(JsonlMetricsListener listener);

    /// <summary>Wrap an existing stream; caller retains ownership unless <paramref name="leaveOpen"/> is false.</summary>
    /// <remarks>
    /// <para>ADR-043 Part 1: <paramref name="flushInterval"/> (default 5s) bounds the worst-case
    /// JSONL tail-to-real-time staleness under shared-disk pressure. Pass <c>TimeSpan.Zero</c>
    /// to opt out (no periodic flush; AutoFlush per-write still applies).</para>
    /// </remarks>
    public JsonlMetricsListener(
        Stream stream,
        bool leaveOpen = true,
        TimeSpan? stateEmissionInterval = null,
        TimeSpan? flushInterval = null)
    {
        // AutoFlush=true so a missed explicit Dispose still leaves the file complete on disk.
        _writer = new StreamWriter(stream, leaveOpen: leaveOpen) { AutoFlush = true };
        _ownsWriter = !leaveOpen;
        _stateTimer = StartTimerIfRequested(stateEmissionInterval, StateTimerTick);
        _flushTimer = StartTimerIfRequested(flushInterval ?? DefaultFlushInterval, FlushTimerTick);
    }

    /// <summary>Open or append to a file.</summary>
    /// <remarks>
    /// <para>ADR-043 Part 1: <paramref name="flushInterval"/> (default 5s) bounds the worst-case
    /// JSONL tail-to-real-time staleness under shared-disk pressure. Pass <c>TimeSpan.Zero</c>
    /// to opt out.</para>
    /// </remarks>
    public JsonlMetricsListener(
        string path,
        TimeSpan? stateEmissionInterval = null,
        TimeSpan? flushInterval = null)
    {
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(stream) { AutoFlush = true };
        _ownsWriter = true;
        _stateTimer = StartTimerIfRequested(stateEmissionInterval, StateTimerTick);
        _flushTimer = StartTimerIfRequested(flushInterval ?? DefaultFlushInterval, FlushTimerTick);
    }

    private Timer? StartTimerIfRequested(TimeSpan? interval, TimerCallback callback)
    {
        if (interval is not { } i || i <= TimeSpan.Zero) return null;
        return new Timer(callback, null, i, i);
    }

    /// <summary>Register a producer invoked on each state-emission tick.</summary>
    public void RegisterStateProducer(StateProducer producer)
    {
        if (producer is null) throw new ArgumentNullException(nameof(producer));
        lock (_gate)
        {
            if (_disposed) return;
            _stateProducers.Add(producer);
        }
    }

    private void StateTimerTick(object? _) => EmitStateSample();

    /// <summary>
    /// Drive every registered state producer once, emitting one sample from each through
    /// the normal record paths. This is the work performed on each periodic state-timer
    /// tick; it is exposed so a caller can capture a sample outside the timer cadence —
    /// deterministic tests, or a final sample before disposal — without racing the timer.
    /// </summary>
    internal void EmitStateSample()
    {
        StateProducer[] snapshot;
        lock (_gate)
        {
            if (_disposed) return;
            if (_stateProducers.Count == 0) return;
            snapshot = _stateProducers.ToArray();
        }
        foreach (var producer in snapshot)
        {
            try { producer(this); }
            catch { /* swallow — observability must never break the producer */ }
        }
    }

    /// <summary>
    /// ADR-043 Part 1: periodic explicit FileStream flush. AutoFlush=true forces the
    /// StreamWriter buffer → FileStream buffer handoff per-line; this tick forces the
    /// FileStream buffer → OS page cache handoff on a bounded cadence. Without this,
    /// under shared-disk pressure the page-cache writeback queue can starve small-writer
    /// flush requests for hours (cycle 9 trigram drain measured 2+ h staleness).
    /// </summary>
    /// <remarks>
    /// Does NOT call fsync — crash recovery is not the goal; live observability is.
    /// The OS page cache is "the file" from the perspective of <c>tail -f</c> and any
    /// in-flight reader. Adding fsync would increase contention with the workload,
    /// the opposite of what we want.
    /// </remarks>
    private void FlushTimerTick(object? _)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try { _writer.BaseStream.Flush(); }
            catch { /* swallow — observability must never break the producer */ }
        }
    }

    /// <inheritdoc/>
    public void OnQueryMetrics(in QueryMetrics metrics)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "query", "event", metrics.Timestamp);
            json.WriteString("profile", metrics.Profile.ToString());
            json.WriteString("kind", metrics.Kind.ToString());
            json.WriteNumber("parse_ms", metrics.ParseTime.TotalMilliseconds);
            json.WriteNumber("exec_ms", metrics.ExecutionTime.TotalMilliseconds);
            json.WriteNumber("rows", metrics.RowsReturned);
            json.WriteBoolean("success", metrics.Success);
            if (metrics.ErrorMessage is not null)
                json.WriteString("error", metrics.ErrorMessage);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnRebuildPhase(in RebuildPhaseMetrics phase)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "rebuild_phase", "event", phase.Timestamp);
            json.WriteString("index", phase.IndexName);
            json.WriteNumber("entries", phase.EntriesProcessed);
            json.WriteNumber("elapsed_ms", phase.Elapsed.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnRebuildProgress(in RebuildProgressMetrics progress)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "rebuild_progress", "event", progress.Timestamp);
            json.WriteString("phase_name", progress.PhaseName);
            json.WriteString("sub_phase", progress.SubPhase);
            json.WriteNumber("entries_processed", progress.EntriesProcessed);
            json.WriteNumber("estimated_total", progress.EstimatedTotal);
            json.WriteNumber("rate_per_sec", progress.RatePerSecond);
            json.WriteNumber("gc_heap_bytes", progress.GcHeapBytes);
            json.WriteNumber("rss_bytes", progress.WorkingSetBytes);
            json.WriteNumber("elapsed_ms", progress.Elapsed.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnDrainProgress(in DrainProgressEvent progress)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "drain_progress", "event", progress.Timestamp);
            json.WriteString("phase_name", progress.PhaseName);
            json.WriteString("sub_phase", progress.SubPhase);
            json.WriteNumber("entries_processed", progress.EntriesProcessed);
            if (progress.EstimatedTotal.HasValue)
                json.WriteNumber("estimated_total", progress.EstimatedTotal.Value);
            json.WriteNumber("rate_per_sec", progress.RatePerSecond);
            json.WriteNumber("gc_heap_bytes", progress.GcHeapBytes);
            json.WriteNumber("rss_bytes", progress.WorkingSetBytes);
            json.WriteNumber("elapsed_ms", progress.Elapsed.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnRebuildComplete(RebuildMetrics summary)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "rebuild_complete", "event", summary.Timestamp);
            json.WriteString("profile", summary.Profile.ToString());
            json.WriteNumber("total_ms", summary.TotalElapsed.TotalMilliseconds);
            json.WriteNumber("phase_count", summary.Phases.Count);
            json.WriteBoolean("no_op", summary.WasNoOp);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnLoadProgress(in LoadProgressMetrics progress)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "load_progress", "event", progress.Timestamp);
            json.WriteNumber("triples", progress.TriplesLoaded);
            json.WriteNumber("elapsed_ms", progress.Elapsed.TotalMilliseconds);
            json.WriteNumber("triples_per_sec", progress.TriplesPerSecond);
            json.WriteNumber("recent_triples_per_sec", progress.RecentTriplesPerSecond);
            json.WriteNumber("gc_heap_bytes", progress.GcHeapBytes);
            json.WriteNumber("rss_bytes", progress.WorkingSetBytes);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnGcEvent(in GcEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "gc", "event", ev.Timestamp);
            json.WriteNumber("generation", ev.Generation);
            json.WriteNumber("pause_ms", ev.PauseDuration.TotalMilliseconds);
            json.WriteNumber("heap_after_bytes", ev.HeapSizeAfterBytes);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnLohDelta(in LohDeltaEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "loh_delta", "event", ev.Timestamp);
            json.WriteNumber("delta_bytes", ev.DeltaBytes);
            json.WriteNumber("total_allocated_bytes", ev.TotalAllocatedBytes);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnRssState(in RssState state)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "rss", "state", state.Timestamp);
            json.WriteNumber("rss_bytes", state.WorkingSetBytes);
            json.WriteNumber("private_bytes", state.PrivateMemoryBytes);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnDiskFreeState(in DiskFreeState state)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "disk_free", "state", state.Timestamp);
            json.WriteString("path", state.Path);
            json.WriteNumber("free_bytes", state.FreeBytes);
            json.WriteNumber("total_bytes", state.TotalBytes);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnAtomInternRate(in AtomInternRate rate)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "atom_intern_rate", "state", rate.Timestamp);
            json.WriteNumber("cumulative_intern", rate.CumulativeIntern);
            json.WriteNumber("rate_per_sec", rate.RatePerSecond);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnAtomLoadFactor(in AtomLoadFactor lf)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "atom_load_factor", "state", lf.Timestamp);
            json.WriteNumber("atom_count", lf.AtomCount);
            json.WriteNumber("bucket_count", lf.BucketCount);
            json.WriteNumber("load_factor", lf.LoadFactor);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnAtomProbeDistance(in AtomProbeDistance dist)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "atom_probe_distance", "state", dist.Timestamp);
            json.WriteNumber("p50", dist.P50);
            json.WriteNumber("p95", dist.P95);
            json.WriteNumber("p99", dist.P99);
            json.WriteNumber("p999", dist.P999);
            json.WriteNumber("max", dist.Max);
            json.WriteNumber("samples", dist.SampleCount);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnAtomRehash(in AtomRehashEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "atom_rehash", "event", ev.Timestamp);
            json.WriteNumber("old_buckets", ev.OldBucketCount);
            json.WriteNumber("new_buckets", ev.NewBucketCount);
            json.WriteNumber("duration_ms", ev.Duration.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnAtomFileGrowth(in AtomFileGrowthEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "atom_file_growth", "event", ev.Timestamp);
            json.WriteString("path", ev.FilePath);
            json.WriteNumber("old_length", ev.OldLengthBytes);
            json.WriteNumber("new_length", ev.NewLengthBytes);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnRunConfiguration(in RunConfigurationEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "run_configuration", "event", ev.Timestamp);
            json.WriteString("profile", ev.Profile);
            json.WriteString("atom_store_implementation", ev.AtomStoreImplementation);
            json.WriteNumber("chunk_buffer_bytes", ev.ChunkBufferBytes);
            json.WriteNumber("resolve_sorter_chunk_size", ev.ResolveSorterChunkSize);
            json.WriteBoolean("disk_backed_assigned_ids", ev.DiskBackedAssignedIds);
            json.WriteNumber("merge_pool_hard_cap", ev.MergeFileStreamPoolHardCap);
            json.WriteNumber("merge_pool_buffer_size", ev.MergeFileStreamBufferSize);
            if (ev.UserPoolSizeOverride.HasValue)
                json.WriteNumber("merge_pool_user_override", ev.UserPoolSizeOverride.Value);
            json.WriteString("store_path", ev.StorePath);
            if (ev.SourceFilePath is not null)
                json.WriteString("source_file", ev.SourceFilePath);
            if (ev.Limit.HasValue)
                json.WriteNumber("limit", ev.Limit.Value);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMergePoolState(in MergePoolState state)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "merge_pool", "state", state.Timestamp);
            json.WriteNumber("open_count", state.OpenCount);
            json.WriteNumber("peak_open_count", state.PeakOpenCount);
            json.WriteNumber("max_open", state.MaxOpen);
            json.WriteNumber("hits", state.Hits);
            json.WriteNumber("misses", state.Misses);
            long totalGets = state.Hits + state.Misses;
            double hitRate = totalGets > 0 ? (double)state.Hits / totalGets : 0.0;
            json.WriteNumber("hit_rate", hitRate);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnSpill(in SpillEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "spill", "event", ev.Timestamp);
            json.WriteNumber("chunk_index", ev.ChunkIndex);
            json.WriteNumber("record_count", ev.RecordCount);
            json.WriteNumber("bytes_written", ev.BytesWritten);
            json.WriteNumber("sort_ms", ev.SortDuration.TotalMilliseconds);
            json.WriteNumber("write_ms", ev.WriteDuration.TotalMilliseconds);
            json.WriteNumber("queue_depth_at_handoff", ev.QueueDepthAtHandoff);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnBulkBuilderCompleted(in BulkBuilderCompletedEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "bulk_builder_completed", "event", ev.Timestamp);
            json.WriteNumber("triple_count", ev.TripleCount);
            json.WriteNumber("atom_occurrence_count", ev.AtomOccurrenceCount);
            json.WriteNumber("spill_count", ev.SpillCount);
            json.WriteNumber("parser_blocked_on_spill_ms", ev.ParserBlockedOnSpill.TotalMilliseconds);
            json.WriteNumber("total_parser_wall_clock_ms", ev.TotalParserWallClock.TotalMilliseconds);
            double blockedFraction = ev.TotalParserWallClock.TotalMilliseconds > 0
                ? ev.ParserBlockedOnSpill.TotalMilliseconds / ev.TotalParserWallClock.TotalMilliseconds
                : 0.0;
            json.WriteNumber("parser_blocked_fraction", blockedFraction);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMergeProgress(in MergeProgressEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "merge_progress", "state", ev.Timestamp);
            json.WriteNumber("records_processed", ev.RecordsProcessed);
            json.WriteNumber("atoms_emitted", ev.AtomsEmitted);
            json.WriteNumber("resolver_records_spilled", ev.ResolverRecordsSpilled);
            json.WriteNumber("pool_open_count", ev.CurrentPoolOpenCount);
            json.WriteNumber("pool_hits", ev.CurrentPoolHits);
            json.WriteNumber("pool_misses", ev.CurrentPoolMisses);
            json.WriteNumber("data_bytes_written", ev.DataBytesWritten);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMergeCompleted(in MergeCompletedEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "merge_completed", "event", ev.Timestamp);
            json.WriteNumber("chunk_count", ev.ChunkCount);
            json.WriteNumber("pool_max_open", ev.PoolMaxOpen);
            json.WriteNumber("pool_peak_open", ev.PoolPeakOpen);
            json.WriteNumber("pool_hits", ev.PoolHits);
            json.WriteNumber("pool_misses", ev.PoolMisses);
            json.WriteNumber("total_gets", ev.TotalGets);
            long totalGets = ev.TotalGets > 0 ? ev.TotalGets : ev.PoolHits + ev.PoolMisses;
            double hitRate = totalGets > 0 ? (double)ev.PoolHits / totalGets : 0.0;
            json.WriteNumber("hit_rate", hitRate);
            json.WriteNumber("atoms_emitted", ev.AtomsEmitted);
            json.WriteNumber("data_bytes", ev.DataBytes);
            json.WriteNumber("duration_ms", ev.Duration.TotalMilliseconds);
            json.WriteNumber("chunks_deleted", ev.ChunksDeleted);
            json.WriteNumber("chunk_bytes_reclaimed", ev.ChunkBytesReclaimed);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMphfBuildStarted(in MphfBuildStartedEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "mphf_build_started", "event", ev.Timestamp);
            json.WriteNumber("atom_count", ev.AtomCount);
            json.WriteNumber("gamma", ev.Gamma);
            json.WriteNumber("max_levels", ev.MaxLevels);
            json.WriteNumber("max_dense_keys", ev.MaxDenseKeys);
            json.WriteNumber("base_seed", ev.BaseSeed);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMphfLevelCompleted(in MphfLevelCompletedEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "mphf_level", "event", ev.Timestamp);
            json.WriteNumber("level_index", ev.LevelIndex);
            json.WriteNumber("remaining_at_entry", ev.RemainingAtEntry);
            json.WriteNumber("bit_count", ev.BitCount);
            json.WriteNumber("placed", ev.Placed);
            json.WriteNumber("bumped", ev.Bumped);
            double placementRatio = ev.RemainingAtEntry > 0
                ? (double)ev.Placed / ev.RemainingAtEntry
                : 0.0;
            json.WriteNumber("placement_ratio", placementRatio);
            json.WriteNumber("level_duration_ms", ev.LevelDuration.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMphfDenseFallback(in MphfDenseFallbackEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "mphf_dense_fallback", "event", ev.Timestamp);
            json.WriteNumber("dense_keys_count", ev.DenseKeysCount);
            json.WriteNumber("levels_used", ev.LevelsUsed);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMphfBuildCompleted(in MphfBuildCompletedEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "mphf_build_completed", "event", ev.Timestamp);
            json.WriteNumber("atom_count", ev.AtomCount);
            json.WriteNumber("level_count", ev.LevelCount);
            json.WriteNumber("dense_keys_count", ev.DenseKeysCount);
            json.WriteNumber("mphf_bytes", ev.MphfBytes);
            json.WriteNumber("idx_bytes", ev.IdxBytes);
            json.WriteNumber("build_duration_ms", ev.BuildDuration.TotalMilliseconds);
            json.WriteNumber("total_duration_ms", ev.TotalDuration.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnBulkTmpCleanup(in BulkTmpCleanupEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "bulk_tmp_cleanup", "event", ev.Timestamp);
            json.WriteString("trigger", ev.Trigger);
            json.WriteNumber("chunks_deleted", ev.ChunksDeleted);
            json.WriteNumber("chunk_bytes_reclaimed", ev.ChunkBytesReclaimed);
            json.WriteNumber("elapsed_ms", ev.ElapsedDuration.TotalMilliseconds);
            json.WriteBoolean("any_delete_failures", ev.AnyDeleteFailures);
            if (ev.FirstFailureMessage is not null)
                json.WriteString("first_failure_message", ev.FirstFailureMessage);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnReadAheadBudget(in ReadAheadBudgetEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "merge_readahead_budget", "event", ev.Timestamp);
            json.WriteNumber("chunk_count", ev.ChunkCount);
            json.WriteNumber("available_memory_bytes", ev.AvailableMemoryBytes);
            json.WriteNumber("max_readahead_bytes", ev.MaxReadAheadBytes);
            json.WriteNumber("requested_buffer_size", ev.RequestedBufferSize);
            json.WriteNumber("effective_buffer_size", ev.EffectiveBufferSize);
            json.WriteNumber("projected_total_bytes", ev.ProjectedTotalBytes);
            json.WriteBoolean("readahead_enabled", ev.ReadAheadEnabled);
            json.WriteString("decision_log", ev.DecisionLog);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnMphfMemoryBudget(in MphfMemoryBudgetEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "mphf_memory_budget", "event", ev.Timestamp);
            json.WriteNumber("atom_count", ev.AtomCount);
            json.WriteNumber("projected_peak_bytes", ev.ProjectedPeakBytes);
            json.WriteNumber("available_memory_bytes", ev.AvailableMemoryBytes);
            json.WriteNumber("memory_fraction", ev.MemoryFraction);
            json.WriteNumber("max_allowed_bytes", ev.MaxAllowedBytes);
            json.WriteBoolean("within_budget", ev.WithinBudget);
            json.WriteString("decision_log", ev.DecisionLog);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnStorePoolCapacity(in StorePoolCapacityEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "store_pool_capacity", "event", ev.Timestamp);
            json.WriteString("pool_path", ev.PoolPath);
            json.WriteNumber("requested_concurrent", ev.RequestedConcurrent);
            json.WriteNumber("concurrency_limit", ev.ConcurrencyLimit);
            json.WriteNumber("disk_limit", ev.DiskLimit);
            json.WriteNumber("capacity", ev.Capacity);
            json.WriteString("bound", ev.Bound.ToString());
            json.WriteNumber("available_bytes", ev.AvailableBytes);
            json.WriteNumber("disk_budget_fraction", ev.DiskBudgetFraction);
            json.WriteNumber("per_store_estimate_bytes", ev.PerStoreEstimateBytes);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnStorePoolRentBlocked(in StorePoolRentBlockedEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "store_pool_rent_blocked", "event", ev.Timestamp);
            json.WriteString("pool_path", ev.PoolPath);
            json.WriteNumber("capacity", ev.Capacity);
            json.WriteNumber("thread_id", ev.ThreadId);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnStorePoolRentResumed(in StorePoolRentResumedEvent ev)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "store_pool_rent_resumed", "event", ev.Timestamp);
            json.WriteString("pool_path", ev.PoolPath);
            json.WriteNumber("thread_id", ev.ThreadId);
            json.WriteNumber("waited_ms", ev.Waited.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnScopeEnter(long scopeId, long parentScopeId, string name, DateTimeOffset timestamp)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "scope_enter", "event", timestamp);
            json.WriteNumber("scope_id", scopeId);
            json.WriteNumber("parent_scope_id", parentScopeId);
            json.WriteString("name", name);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    /// <inheritdoc/>
    public void OnScopeExit(long scopeId, TimeSpan duration, DateTimeOffset timestamp)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteHeader(json, "scope_exit", "event", timestamp);
            json.WriteNumber("scope_id", scopeId);
            json.WriteNumber("duration_ms", duration.TotalMilliseconds);
            json.WriteEndObject();
        }
        WriteBufferedLine(buffer);
    }

    private static void WriteHeader(Utf8JsonWriter json, string phase, string recordKind, DateTimeOffset timestamp)
    {
        json.WriteStartObject();
        json.WriteString("schema_version", SchemaVersion);
        json.WriteString("phase", phase);
        json.WriteString("record_kind", recordKind);
        json.WriteString("ts", timestamp.ToString("o"));
    }

    private void WriteBufferedLine(MemoryStream buffer)
    {
        var json = System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        lock (_gate)
        {
            if (_disposed) return;
            _writer.WriteLine(json);
        }
    }

    /// <summary>
    /// Write a caller-serialized JSON line under the listener's lock. Lets external
    /// producers (e.g. the CLI's load-progress path) share the listener's writer so every
    /// record goes through one lock and one buffer. Caller is responsible for including
    /// <c>schema_version</c> and <c>kind</c> if downstream consumers require them.
    /// </summary>
    public void WriteLine(string jsonLine)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _writer.WriteLine(jsonLine);
        }
    }

    /// <summary>Write what is buffered to the stream.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _writer.Flush();
        }
    }

    /// <summary>Stop the timers and write what is buffered. The stream is closed when the listener owns it.</summary>
    public void Dispose()
    {
        _stateTimer?.Dispose();
        _flushTimer?.Dispose();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _writer.Flush();
            if (_ownsWriter)
                _writer.Dispose();
        }
    }
}
