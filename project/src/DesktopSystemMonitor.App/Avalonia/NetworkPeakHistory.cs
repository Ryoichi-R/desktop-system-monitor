using DesktopSystemMonitor.Core.Platform;
using DesktopSystemMonitor.Core.Sampling;
using DesktopSystemMonitor.Core.Formatting;

namespace DesktopSystemMonitor.App;

internal sealed class NetworkPeakHistory
{
    private RecentPeakTracker _receive = new();
    private RecentPeakTracker _send = new();
    private string? _identity;
    private DateTimeOffset? _lastUpdate;
    private DateTimeOffset? _lastValid;
    private long? _lastSampleTicks;
    internal int Seconds { get; private set; } = 60;
    internal RateUnitSystem Unit { get; set; }
    internal string Receive => FormatPeak(_receive.Peak);
    internal string Send => FormatPeak(_send.Peak);

    internal void SetWindow(int seconds)
    {
        if (seconds is < 10 or > 60) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (seconds == Seconds) return;
        Seconds = seconds;
        _receive = new(TimeSpan.FromSeconds(seconds));
        _send = new(TimeSpan.FromSeconds(seconds));
        Clear();
    }

    internal void Update(SensorHostMetricGroup<SensorHostNetworkInterfaceReading> group, DateTimeOffset now, double maximumGapSeconds = SampleGapPolicy.MinimumSeconds)
    {
        // Like the CPU peak, a brief warmup keeps the peak, but a real gap,
        // a backward clock or a different interface set starts over.
        if (now < _lastUpdate || now - _lastValid > TimeSpan.FromSeconds(maximumGapSeconds)) Clear();
        _lastUpdate = now;
        if (group.Status == SensorHostMetricStatus.WarmingUp) { Trim(now); return; }
        if (group.Status != SensorHostMetricStatus.Ok || group.Values.Length == 0) { Clear(); return; }
        string identity = string.Join(";", group.Values.OrderBy(v => v.InterfaceIndex).Select(v => $"{v.InterfaceIndex}:{v.Name}"));
        if (identity != _identity) Clear();
        _identity = identity;
        double receive = 0, send = 0;
        bool warming = false;
        foreach (var item in group.Values)
        {
            var rxMetric = item.ReceiveBytesPerSecond;
            var txMetric = item.SendBytesPerSecond;
            if (rxMetric.Status == SensorHostMetricStatus.Ok && txMetric.Status == SensorHostMetricStatus.Ok
                && rxMetric.Value is double rx && txMetric.Value is double tx
                && double.IsFinite(rx) && double.IsFinite(tx) && rx >= 0 && tx >= 0)
            {
                receive += rx;
                send += tx;
            }
            else if (rxMetric.Status is SensorHostMetricStatus.Ok or SensorHostMetricStatus.WarmingUp
                && txMetric.Status is SensorHostMetricStatus.Ok or SensorHostMetricStatus.WarmingUp
                && (rxMetric.Status == SensorHostMetricStatus.WarmingUp || txMetric.Status == SensorHostMetricStatus.WarmingUp))
            {
                warming = true;
            }
            else
            {
                Clear();
                return;
            }
        }
        // A partial total would understate the peak; wait for every interface.
        if (warming) { Trim(now); return; }
        if (!double.IsFinite(receive) || !double.IsFinite(send)) { Clear(); return; }
        if (_lastSampleTicks == group.SampledAtMonotonicTicks) { Trim(now); return; }
        _lastSampleTicks = group.SampledAtMonotonicTicks;
        _receive.Add(now, receive);
        _send.Add(now, send);
        _lastValid = now;
    }

    private string FormatPeak(double peak) => double.IsFinite(peak) ? BytesPerSecondFormatter.Format(peak, Unit) : "--";

    private void Trim(DateTimeOffset now)
    {
        _receive.GetPeak(now);
        _send.GetPeak(now);
    }

    private void Clear()
    {
        _receive.Clear();
        _send.Clear();
        _identity = null;
        _lastValid = null;
        _lastSampleTicks = null;
    }
}
