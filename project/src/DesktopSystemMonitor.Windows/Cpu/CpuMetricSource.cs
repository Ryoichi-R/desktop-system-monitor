using DesktopSystemMonitor.Core.Metrics;

namespace DesktopSystemMonitor.Windows.Cpu;

/// <summary>
/// Reads CPU utilization from <c>Processor Information(_Total)\% Processor Time</c>
/// (share of non-idle time), falling back to <c>% Processor Utility</c> only when
/// Time cannot be read, and estimates current frequency from
/// <c>% Processor Performance</c> times the MaxMhz reported by
/// <c>CallNtPowerInformation</c>. Both are considered warming up until the first
/// successful post-open collection.
/// </summary>
public sealed class CpuMetricSource : IMetricSource<CpuSnapshot>
{
    internal const string TimePath = @"\Processor Information(_Total)\% Processor Time";
    internal const string UtilityPath = @"\Processor Information(_Total)\% Processor Utility";
    internal const string PerformancePath = @"\Processor Information(_Total)\% Processor Performance";

    private readonly ICpuCounterReader _reader;
    private readonly uint _maxMhz;
    private int _samplesCollected;
    private readonly Action<CpuUtilizationSource>? _onSourceChanged;
    private CpuUtilizationSource? _lastSource;

    public CpuMetricSource()
        : this(new PdhCpuCounterReader(), ProcessorPowerInformation.GetMaxMhz())
    {
    }

    internal CpuMetricSource(Action<CpuUtilizationSource>? onSourceChanged)
        : this(new PdhCpuCounterReader(), ProcessorPowerInformation.GetMaxMhz(), onSourceChanged)
    {
    }

    internal CpuMetricSource(ICpuCounterReader reader, uint maxMhz, Action<CpuUtilizationSource>? onSourceChanged = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
        _onSourceChanged = onSourceChanged;
        // Utility stays registered as the fallback series; Performance feeds the
        // frequency estimate. A failed registration only makes that series unreadable.
        _reader.TryAddCounter(TimePath);
        _reader.TryAddCounter(UtilityPath);
        _reader.TryAddCounter(PerformancePath);
        _maxMhz = maxMhz;
    }

    public ValueTask<CpuSnapshot> SampleAsync(CancellationToken cancellationToken)
    {
        if (!_reader.Collect())
        {
            ObserveSource(CpuUtilizationSource.None);
            return ValueTask.FromResult(CpuSnapshot.Unavailable());
        }
        // First successful collect only establishes the baseline for rate counters.
        if (_samplesCollected == 0)
        {
            _samplesCollected = 1;
            return ValueTask.FromResult(CpuSnapshot.Warmup());
        }

        bool hasTime = _reader.TryGetDouble(TimePath, out double time);
        bool hasUtility = _reader.TryGetDouble(UtilityPath, out double utility);
        CpuUtilizationSelection selection = CpuUtilizationSelector.Select(hasTime, time, hasUtility, utility);
        ObserveSource(selection.Source);
        double raw = selection.Raw;
        double clampedUtil = double.IsNaN(raw) ? double.NaN : Math.Clamp(raw, 0d, 100d);

        MetricStatus freqStatus = MetricStatus.Ok;
        double freqMhz;
        if (_maxMhz == 0)
        {
            freqStatus = MetricStatus.Unavailable;
            freqMhz = double.NaN;
        }
        else if (_reader.TryGetDouble(PerformancePath, out double perf))
        {
            freqMhz = _maxMhz * perf / 100d;
            if (double.IsNaN(freqMhz) || freqMhz < 0)
            {
                freqStatus = MetricStatus.Unavailable;
                freqMhz = double.NaN;
            }
        }
        else
        {
            freqStatus = MetricStatus.Unavailable;
            freqMhz = double.NaN;
        }

        return ValueTask.FromResult(new CpuSnapshot
        {
            UtilizationStatus = selection.Status,
            UtilizationPercent = clampedUtil,
            FrequencyStatus = freqStatus,
            FrequencyMhz = freqMhz,
            FrequencyIsEstimate = true,
            RawUtilizationPercent = double.IsNaN(raw) ? null : raw,
        });
    }

    public void ResetBaseline()
    {
        _samplesCollected = 0;
        _lastSource = null;
    }

    private void ObserveSource(CpuUtilizationSource source)
    {
        if (_lastSource == source || (_lastSource is null && source == CpuUtilizationSource.None))
        {
            return;
        }
        bool report = _lastSource.HasValue || source == CpuUtilizationSource.ProcessorUtility;
        _lastSource = source;
        if (report)
        {
            _onSourceChanged?.Invoke(source);
        }
    }

    public void Dispose()
    {
        _reader.Dispose();
    }
}
