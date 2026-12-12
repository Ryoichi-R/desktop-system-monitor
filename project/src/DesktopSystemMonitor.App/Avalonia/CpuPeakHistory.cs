using DesktopSystemMonitor.Core.Platform;
using DesktopSystemMonitor.Core.Sampling;
namespace DesktopSystemMonitor.App;

internal sealed class CpuPeakHistory
{
    private RecentPeakTracker _tracker = new();
    private DateTimeOffset? _lastUpdate;
    private DateTimeOffset? _lastValid;
    private long? _lastSampleTicks;
    internal int Seconds { get; private set; } = 60;
    internal string Text { get; private set; } = "60s max --";
    internal void SetWindow(int seconds)
    {
        if (seconds is < 10 or > 60) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (Seconds == seconds) return;
        Seconds = seconds;
        _tracker = new(TimeSpan.FromSeconds(seconds));
        _lastUpdate = _lastValid = null;
        _lastSampleTicks = null;
        Text = $"{Seconds}s max --";
    }
    internal void Update(SensorHostMetricValue metric, DateTimeOffset now, double maximumGapSeconds = SampleGapPolicy.MinimumSeconds)
    {
        if (now < _lastUpdate || now - _lastValid > TimeSpan.FromSeconds(maximumGapSeconds))
        {
            _tracker.Clear();
            _lastValid = null;
            _lastSampleTicks = null;
        }
        _lastUpdate = now;
        if (metric.Status == SensorHostMetricStatus.Ok && metric.Value is double value && value is >= 0 and <= 100)
        {
            // A cached response can update the display, but not the peak's age.
            if (_lastSampleTicks != metric.SampledAtMonotonicTicks)
            {
                _tracker.Add(now, value);
                _lastValid = now;
                _lastSampleTicks = metric.SampledAtMonotonicTicks;
            }
        }
        else if (metric.Status != SensorHostMetricStatus.WarmingUp)
        {
            _tracker.Clear();
            _lastValid = null;
            _lastSampleTicks = null;
        }
        double peak = _tracker.GetPeak(now);
        Text = double.IsFinite(peak) ? $"{Seconds}s max {peak:0}%" : $"{Seconds}s max --";
    }
}
