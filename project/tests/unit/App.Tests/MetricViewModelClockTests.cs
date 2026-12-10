using System;
using DesktopSystemMonitor.Core.Formatting;
using DesktopSystemMonitor.Core.Metrics;
using DesktopSystemMonitor.Core.Settings;
using Xunit;

namespace DesktopSystemMonitor.App.Tests;

public sealed class MetricViewModelClockTests
{
    private static readonly AppSettings Settings = new() { ShowRecentPeaks = true, ShowNetworkPeaks = true };

    [Fact]
    public void backward_clock_jump_restarts_peaks_instead_of_freezing_them()
    {
        var vm = new MetricViewModel();
        DateTimeOffset start = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        vm.Apply(Sample(start, memoryPercent: 95, receive: 900_000), RateUnitSystem.DecimalBytes, Settings);
        vm.Apply(Sample(start.AddSeconds(1), memoryPercent: 5, receive: 1_000), RateUnitSystem.DecimalBytes, Settings);
        Assert.Equal(95 / 100d * 225d, vm.MemoryPeakOffset, 6);

        DateTimeOffset afterJump = start.AddMinutes(-30);
        vm.Apply(Sample(afterJump, memoryPercent: 10, receive: 2_000), RateUnitSystem.DecimalBytes, Settings);

        Assert.Equal(10 / 100d * 225d, vm.MemoryPeakOffset, 6);
        Assert.Equal(BytesPerSecondFormatter.Format(2_000, RateUnitSystem.DecimalBytes), vm.NetworkPeakRx);

        vm.Apply(Sample(afterJump.AddSeconds(1), memoryPercent: 30, receive: 3_000), RateUnitSystem.DecimalBytes, Settings);

        Assert.Equal(30 / 100d * 225d, vm.MemoryPeakOffset, 6);
        Assert.Equal(BytesPerSecondFormatter.Format(3_000, RateUnitSystem.DecimalBytes), vm.NetworkPeakRx);
    }

    [Fact]
    public void forward_samples_keep_the_recent_peak()
    {
        var vm = new MetricViewModel();
        DateTimeOffset start = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        vm.Apply(Sample(start, memoryPercent: 80, receive: 5_000), RateUnitSystem.DecimalBytes, Settings);
        vm.Apply(Sample(start.AddSeconds(1), memoryPercent: 20, receive: 1_000), RateUnitSystem.DecimalBytes, Settings);

        Assert.Equal(80 / 100d * 225d, vm.MemoryPeakOffset, 6);
        Assert.Equal(BytesPerSecondFormatter.Format(5_000, RateUnitSystem.DecimalBytes), vm.NetworkPeakRx);
    }

    private static MetricSnapshot Sample(DateTimeOffset takenAt, double memoryPercent, double receive)
    {
        MetricSnapshot initial = MetricSnapshot.Warmup(takenAt);
        return initial with
        {
            Memory = initial.Memory with { Status = MetricStatus.Ok, UtilizationPercent = memoryPercent },
            Network = new NetworkSnapshot
            {
                Adapters = [],
                AggregateStatus = MetricStatus.Ok,
                AggregateBytesReceivedPerSecond = receive,
                AggregateBytesSentPerSecond = 100,
            },
        };
    }
}
