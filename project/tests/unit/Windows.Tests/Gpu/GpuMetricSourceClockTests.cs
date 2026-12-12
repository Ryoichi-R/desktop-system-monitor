using DesktopSystemMonitor.Windows.Gpu;
using Xunit;

namespace DesktopSystemMonitor.Windows.Tests.Gpu;

public sealed class GpuMetricSourceClockTests
{
    [Fact]
    public async Task wildcard_refresh_uses_injected_clock_boundary()
    {
        DateTimeOffset start = new(2026, 7, 12, 0, 0, 0, TimeSpan.Zero);
        var clock = new ManualMetricClock { UtcNow = start };
        using var source = new GpuMetricSource(
            TimeSpan.FromSeconds(5),
            [new DxgiAdapterInfo(1, "Test GPU", 1, 0, 0, false)],
            clock);
        Assert.Equal(1, source.WildcardRefreshCount);

        clock.UtcNow = start.AddHours(1);
        clock.Elapsed = TimeSpan.FromSeconds(5) - TimeSpan.FromTicks(1);
        _ = await source.SampleAsync(default);
        Assert.Equal(1, source.WildcardRefreshCount);

        clock.UtcNow = start.AddHours(-1);
        clock.Elapsed = TimeSpan.FromSeconds(5);
        _ = await source.SampleAsync(default);
        Assert.Equal(2, source.WildcardRefreshCount);
    }
}
