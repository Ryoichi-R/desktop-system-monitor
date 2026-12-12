using DesktopSystemMonitor.Core.Utility;

namespace DesktopSystemMonitor.Windows.Tests;

internal sealed class ManualMetricClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UnixEpoch;
    public TimeSpan Elapsed { get; set; }
    public long GetTimestampTicks() => Elapsed.Ticks;
    public double TicksToSeconds(long deltaTicks) => TimeSpan.FromTicks(deltaTicks).TotalSeconds;
}
