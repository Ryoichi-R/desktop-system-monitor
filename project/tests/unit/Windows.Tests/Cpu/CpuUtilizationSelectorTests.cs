using DesktopSystemMonitor.Core.Metrics;
using DesktopSystemMonitor.Windows.Cpu;
using Xunit;

namespace DesktopSystemMonitor.Windows.Tests.Cpu;

public sealed class CpuUtilizationSelectorTests
{
    [Fact]
    public void valid_time_is_preferred_over_valid_utility()
    {
        CpuUtilizationSelection selection = CpuUtilizationSelector.Select(true, 100, true, 25);

        Assert.Equal(MetricStatus.Ok, selection.Status);
        Assert.Equal(100, selection.Raw);
        Assert.Equal(CpuUtilizationSource.ProcessorTime, selection.Source);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void non_finite_time_falls_back_to_utility_even_when_reported_as_read(double time)
    {
        CpuUtilizationSelection selection = CpuUtilizationSelector.Select(true, time, true, 25);

        Assert.Equal(MetricStatus.Ok, selection.Status);
        Assert.Equal(25, selection.Raw);
        Assert.Equal(CpuUtilizationSource.ProcessorUtility, selection.Source);
    }

    [Fact]
    public void unread_time_falls_back_to_utility()
    {
        CpuUtilizationSelection selection = CpuUtilizationSelector.Select(false, 90, true, 25);

        Assert.Equal(MetricStatus.Ok, selection.Status);
        Assert.Equal(25, selection.Raw);
        Assert.Equal(CpuUtilizationSource.ProcessorUtility, selection.Source);
    }

    [Theory]
    [InlineData(false, 50d, false, 50d)]
    [InlineData(true, double.NaN, true, double.PositiveInfinity)]
    [InlineData(false, 50d, true, double.NegativeInfinity)]
    public void no_usable_series_is_unavailable(bool hasTime, double time, bool hasUtility, double utility)
    {
        CpuUtilizationSelection selection = CpuUtilizationSelector.Select(hasTime, time, hasUtility, utility);

        Assert.Equal(MetricStatus.Unavailable, selection.Status);
        Assert.True(double.IsNaN(selection.Raw));
        Assert.Equal(CpuUtilizationSource.None, selection.Source);
    }
}
