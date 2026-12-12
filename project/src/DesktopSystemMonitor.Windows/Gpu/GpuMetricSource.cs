using DesktopSystemMonitor.Core.Metrics;
using DesktopSystemMonitor.Core.Utility;
using DesktopSystemMonitor.Windows.Pdh;

namespace DesktopSystemMonitor.Windows.Gpu;

internal interface IGpuCounterQuery : IDisposable
{
    IReadOnlyList<string> CounterPaths { get; }
    bool TryAddCounter(ExpandedCounter counter);
    bool RemoveCounter(string englishPath);
    bool Collect();
    bool TryGetDouble(string englishPath, out double value);
}

internal sealed class PdhGpuCounterQuery : IGpuCounterQuery
{
    private readonly PdhQuery _query = new();

    public IReadOnlyList<string> CounterPaths => _query.CounterPaths;
    public bool TryAddCounter(ExpandedCounter counter) => _query.TryAddCounter(counter);
    public bool RemoveCounter(string englishPath) => _query.RemoveCounter(englishPath);
    public bool Collect() => _query.Collect();
    public bool TryGetDouble(string englishPath, out double value) => _query.TryGetDouble(englishPath, out value);
    public void Dispose() => _query.Dispose();
}

/// <summary>
/// Aggregates the <c>GPU Engine(*)\Utilization Percentage</c> counters into a
/// per-adapter representative value using the busiest-engine rule, and matches
/// them with <c>GPU Adapter Memory(*)\Dedicated Usage</c> and DXGI
/// <c>DedicatedVideoMemory</c> by adapter LUID.
///
/// The wildcard instance set is refreshed on a fixed cadence to catch new
/// processes; when the LUID set from GPU Engine no longer matches DXGI's set
/// we re-run DXGI enumeration as well.
///
/// A counter added by a refresh (for example, a process that starts using the
/// GPU) has no rate baseline on the collect that follows. Only that counter is
/// skipped for one sample; the source as a whole warms up again only when no
/// previously established counter remains.
/// </summary>
public sealed class GpuMetricSource : IGpuMetricSource
{
    private const string EngineWildcard = @"\GPU Engine(*)\Utilization Percentage";
    private const string MemoryWildcard = @"\GPU Adapter Memory(*)\Dedicated Usage";

    private readonly TimeSpan _refreshInterval;
    private readonly IReadOnlyList<DxgiAdapterInfo> _dxgiOverride;
    private readonly IClock _clock;
    private readonly Func<string, IReadOnlyList<ExpandedCounter>> _expandCounters;
    private readonly Func<IGpuCounterQuery> _queryFactory;
    private readonly HashSet<string> _awaitingBaseline = new(StringComparer.Ordinal);
    private IGpuCounterQuery _query;
    private long _lastRefreshTicks;
    private long _lastDxgiEnumTicks;
    private IReadOnlyList<DxgiAdapterInfo> _dxgi = Array.Empty<DxgiAdapterInfo>();
    private Dictionary<string, (ExpandedCounter Counter, bool IsEngine)> _instances = new(StringComparer.Ordinal);
    private int _samplesCollected;
    private readonly PreferredAdapterSelectionStore _preferredAdapter = new();
    private readonly GpuRecoveryTracker _recovery = new();
    private readonly GpuRecoveryTracker _memoryRecovery = new();

    internal int WildcardRefreshCount { get; private set; }

    public GpuMetricSource() : this(TimeSpan.FromSeconds(5), Array.Empty<DxgiAdapterInfo>(), new SystemClock())
    {
    }

    internal GpuMetricSource(TimeSpan refreshInterval, IReadOnlyList<DxgiAdapterInfo> dxgiOverride)
        : this(refreshInterval, dxgiOverride, new SystemClock())
    {
    }

    internal GpuMetricSource(
        TimeSpan refreshInterval,
        IReadOnlyList<DxgiAdapterInfo> dxgiOverride,
        IClock clock)
        : this(refreshInterval, dxgiOverride, clock, PdhQuery.ExpandCounters, () => new PdhGpuCounterQuery())
    {
    }

    internal GpuMetricSource(
        TimeSpan refreshInterval,
        IReadOnlyList<DxgiAdapterInfo> dxgiOverride,
        IClock clock,
        Func<string, IReadOnlyList<ExpandedCounter>> expandCounters,
        Func<IGpuCounterQuery> queryFactory)
    {
        _refreshInterval = refreshInterval;
        _dxgiOverride = dxgiOverride;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _expandCounters = expandCounters ?? throw new ArgumentNullException(nameof(expandCounters));
        _queryFactory = queryFactory ?? throw new ArgumentNullException(nameof(queryFactory));
        _query = _queryFactory();
        RefreshWildcards(force: true);
        _lastRefreshTicks = _clock.GetTimestampTicks();
    }

    public ValueTask<GpuSnapshot> SampleAsync(CancellationToken cancellationToken)
    {
        long now = _clock.GetTimestampTicks();
        if (_clock.TicksToSeconds(now - _lastRefreshTicks) >= _refreshInterval.TotalSeconds)
        {
            RefreshWildcards(force: false);
            _lastRefreshTicks = now;
        }

        bool collected = _query.Collect();
        if (!collected)
        {
            if (_recovery.RecordCollectResult(succeeded: false))
            {
                _ = TryRebuildQuery();
            }
            return ValueTask.FromResult(GpuSnapshot.Unavailable());
        }
        _ = _recovery.RecordCollectResult(succeeded: true);
        // This collect gives every newly added counter its baseline.
        HashSet<string>? baselineOnly = _awaitingBaseline.Count == 0 ? null : new(_awaitingBaseline, StringComparer.Ordinal);
        _awaitingBaseline.Clear();
        if (_samplesCollected == 0)
        {
            _samplesCollected = 1;
            return ValueTask.FromResult(GpuSnapshot.Warmup());
        }

        var engineReadings = new List<GpuEngineReading>();
        var memoryReadings = new List<GpuMemoryReading>();
        int expectedEngineValues = 0;
        int expectedMemoryValues = 0;
        int validEngineValues = 0;
        int validMemoryValues = 0;
        foreach (string path in _query.CounterPaths)
        {
            if (baselineOnly?.Contains(path) == true)
            {
                continue;
            }
            var (counter, isEngine) = _instances[path];
            string instance = counter.Instance;
            if (isEngine)
            {
                expectedEngineValues++;
            }
            else
            {
                expectedMemoryValues++;
            }
            if (!_query.TryGetDouble(path, out double value))
            {
                continue;
            }
            if (isEngine)
            {
                if (!GpuInstanceName.TryParse(instance, out var parsed))
                {
                    continue;
                }
                validEngineValues++;
                engineReadings.Add(new GpuEngineReading(
                    parsed.Luid,
                    parsed.PhysicalAdapter,
                    parsed.EngineIndex,
                    parsed.EngineType,
                    value));
            }
            else if (GpuInstanceName.TryParseMemory(instance, out var memory))
            {
                validMemoryValues++;
                memoryReadings.Add(new GpuMemoryReading(memory.Luid, (long)Math.Clamp(value, 0, long.MaxValue)));
            }
        }
        bool rebuildForEngine = _recovery.RecordFormattedValues(expectedEngineValues, validEngineValues);
        bool rebuildForMemory = _memoryRecovery.RecordFormattedValues(expectedMemoryValues, validMemoryValues);
        if (rebuildForEngine || rebuildForMemory)
        {
            _ = TryRebuildQuery();
            return ValueTask.FromResult(GpuSnapshot.Unavailable());
        }
        EnsureDxgiMatches(engineReadings.Select(reading => reading.Luid)
            .Concat(memoryReadings.Select(reading => reading.Luid)));
        return ValueTask.FromResult(GpuMetricAggregator.Aggregate(
            engineReadings,
            memoryReadings,
            _dxgi,
            _preferredAdapter.Value));
    }

    public void SetPreferredAdapter(ulong? luid) => _preferredAdapter.Set(luid);

    public int CounterCount => _query.CounterPaths.Count;

    private void EnsureDxgiMatches(IEnumerable<ulong> observedLuids)
    {
        if (_dxgiOverride.Count > 0)
        {
            return;
        }
        var known = _dxgi.Where(adapter => !adapter.IsSoftware).Select(adapter => adapter.Luid).ToHashSet();
        if (!observedLuids.Any(luid => !known.Contains(luid)))
        {
            return;
        }
        try
        {
            _dxgi = DxgiAdapterEnumerator.Enumerate();
            _lastDxgiEnumTicks = _clock.GetTimestampTicks();
        }
        catch
        {
            // Preserve the prior cache and retry on the next mismatch.
        }
    }

    private bool TryRebuildQuery()
    {
        IGpuCounterQuery replacement;
        try
        {
            replacement = _queryFactory();
        }
        catch
        {
            return false;
        }

        IGpuCounterQuery previous = _query;
        HashSet<string> previousAwaitingBaseline = new(_awaitingBaseline, StringComparer.Ordinal);
        _query = replacement;
        _awaitingBaseline.Clear();
        try
        {
            RefreshWildcards(force: true);
            _samplesCollected = 0;
            _lastRefreshTicks = _clock.GetTimestampTicks();
            _recovery.Reset();
            _memoryRecovery.Reset();
            previous.Dispose();
            return true;
        }
        catch
        {
            _query = previous;
            _awaitingBaseline.Clear();
            _awaitingBaseline.UnionWith(previousAwaitingBaseline);
            replacement.Dispose();
            return false;
        }
    }

    private void RefreshWildcards(bool force)
    {
        WildcardRefreshCount++;
        // Rebuild the DXGI cache on first use/force and at most once every
        // 30 seconds during periodic wildcard refresh.
        if (_dxgiOverride.Count > 0)
        {
            _dxgi = _dxgiOverride;
        }
        else if (force || _clock.TicksToSeconds(_clock.GetTimestampTicks() - _lastDxgiEnumTicks) >= 30)
        {
            try
            {
                _dxgi = DxgiAdapterEnumerator.Enumerate();
            }
            catch
            {
                _dxgi = Array.Empty<DxgiAdapterInfo>();
            }
            _lastDxgiEnumTicks = _clock.GetTimestampTicks();
        }

        var desired = new Dictionary<string, (ExpandedCounter Counter, bool IsEngine)>(StringComparer.Ordinal);
        foreach (var counter in _expandCounters(EngineWildcard)) desired[counter.EnglishPath] = (counter, true);
        foreach (var counter in _expandCounters(MemoryWildcard)) desired[counter.EnglishPath] = (counter, false);

        var current = _query.CounterPaths.ToHashSet(StringComparer.Ordinal);
        foreach (var path in current)
        {
            if (!desired.ContainsKey(path) && _query.RemoveCounter(path)) _awaitingBaseline.Remove(path);
        }
        int added = 0;
        foreach (var (counter, _) in desired.Values)
        {
            if (!current.Contains(counter.EnglishPath) && _query.TryAddCounter(counter))
            {
                added++;
                _awaitingBaseline.Add(counter.EnglishPath);
            }
        }
        _instances = desired;
        if (added > 0 && _query.CounterPaths.All(_awaitingBaseline.Contains))
        {
            // No established counter is left to report from, so the whole
            // source needs one more warmup tick for the new rate counters.
            _samplesCollected = 0;
        }
    }

    public void ResetBaseline()
    {
        _samplesCollected = 0;
        _recovery.Reset();
        _memoryRecovery.Reset();
        _ = TryRebuildQuery();
    }

    public void Dispose()
    {
        _query.Dispose();
    }

}

internal sealed class PreferredAdapterSelectionStore
{
    private sealed record Selection(ulong? Value);

    private Selection _selection = new(null);

    internal ulong? Value => Volatile.Read(ref _selection).Value;

    internal void Set(ulong? value) => Volatile.Write(ref _selection, new Selection(value));
}
