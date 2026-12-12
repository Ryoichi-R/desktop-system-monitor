using System.Diagnostics;
using DesktopSystemMonitor.Core.Platform;

namespace DesktopSystemMonitor.Mac.SensorHost;

// An off-schedule request (for example, opening the process window right
// after a timer sample) would otherwise turn a few milliseconds of counter
// deltas into a rate. Reuse the last result and keep every baseline.
internal sealed class RecentMetricsCache
{
    private SensorHostMetrics? _metrics;
    private long _tick;
    private DateTimeOffset _wall;

    internal bool TryGet(long now, DateTimeOffset wall, out SensorHostMetrics metrics)
    {
        metrics = _metrics ?? SensorHostMetrics.Empty;
        return _metrics is not null &&
            SampleGapPolicy.IsTooShortForRate((now - _tick) / (double)Stopwatch.Frequency, wall - _wall);
    }

    internal void Store(long now, DateTimeOffset wall, SensorHostMetrics metrics)
    {
        _metrics = metrics;
        _tick = now;
        _wall = wall;
    }
}
