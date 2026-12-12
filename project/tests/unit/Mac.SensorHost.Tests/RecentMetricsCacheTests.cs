using System.Diagnostics;
using DesktopSystemMonitor.Core.Platform;
using Xunit;

namespace DesktopSystemMonitor.Mac.SensorHost.Tests;

public sealed class RecentMetricsCacheTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
    private static long Tick(double second) => (long)((second + 1) * Stopwatch.Frequency);

    [Fact]
    public void Reuses_Only_Inside_The_Minimum_Rate_Window_On_Both_Clocks()
    {
        var cache = new RecentMetricsCache();
        Assert.False(cache.TryGet(Tick(0), Epoch, out _));
        var metrics = SensorHostMetrics.Empty with { CpuUtilizationPercent = SensorHostMetricValue.Ok(42, Tick(0)) };
        cache.Store(Tick(0), Epoch, metrics);

        Assert.True(cache.TryGet(Tick(0.2), Epoch.AddSeconds(0.2), out var reused));
        Assert.Equal(42, reused.CpuUtilizationPercent.Value);
        Assert.False(cache.TryGet(Tick(SampleGapPolicy.MinimumRateWindowSeconds), Epoch.AddSeconds(SampleGapPolicy.MinimumRateWindowSeconds), out _));
        // Sleep stops the monotonic clock but not the wall clock.
        Assert.False(cache.TryGet(Tick(0.2), Epoch.AddSeconds(30), out _));
        Assert.False(cache.TryGet(Tick(0.2), Epoch.AddSeconds(-1), out _));
        Assert.False(cache.TryGet(Tick(0), Epoch, out _));
    }
}
