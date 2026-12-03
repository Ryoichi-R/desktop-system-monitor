using DesktopSystemMonitor.Core.Metrics;
using DesktopSystemMonitor.Windows.Cpu;
using Xunit;

namespace DesktopSystemMonitor.Windows.Tests.Cpu;

public sealed class CpuMetricSourceTests
{
    private const uint MaxMhz = 4000;

    public static TheoryData<double?, double?, MetricStatus, double, double?> SelectionCases => new()
    {
        // Time, Utility (null = TryGetDouble fails), status, displayed, raw
        { 100d, 25d, MetricStatus.Ok, 100d, 100d },
        { 0d, 25d, MetricStatus.Ok, 0d, 0d },
        { 101d, 25d, MetricStatus.Ok, 100d, 101d },
        { 40d, null, MetricStatus.Ok, 40d, 40d },
        { null, 130d, MetricStatus.Ok, 100d, 130d },
        { null, null, MetricStatus.Unavailable, double.NaN, null },
    };

    [Theory]
    [MemberData(nameof(SelectionCases))]
    public async Task sample_after_warmup_uses_time_then_utility(
        double? time,
        double? utility,
        MetricStatus expectedStatus,
        double expectedPercent,
        double? expectedRaw)
    {
        var reader = new FakeCpuCounterReader();
        reader.Set(CpuMetricSource.TimePath, time);
        reader.Set(CpuMetricSource.UtilityPath, utility);
        reader.Set(CpuMetricSource.PerformancePath, 25);
        using var source = new CpuMetricSource(reader, MaxMhz);

        Assert.Equal(MetricStatus.WarmingUp, (await source.SampleAsync(default)).UtilizationStatus);
        CpuSnapshot snapshot = await source.SampleAsync(default);

        Assert.Equal(expectedStatus, snapshot.UtilizationStatus);
        Assert.Equal(expectedPercent, snapshot.UtilizationPercent);
        Assert.Equal(expectedRaw, snapshot.RawUtilizationPercent);
    }

    [Fact]
    public async Task time_registration_failure_falls_back_to_utility()
    {
        var reader = new FakeCpuCounterReader();
        reader.FailRegistration(CpuMetricSource.TimePath);
        reader.Set(CpuMetricSource.TimePath, 100);
        reader.Set(CpuMetricSource.UtilityPath, 25);
        reader.Set(CpuMetricSource.PerformancePath, 25);
        using var source = new CpuMetricSource(reader, MaxMhz);

        await source.SampleAsync(default);
        CpuSnapshot snapshot = await source.SampleAsync(default);

        Assert.Equal(MetricStatus.Ok, snapshot.UtilizationStatus);
        Assert.Equal(25, snapshot.UtilizationPercent);
        Assert.Equal(25, snapshot.RawUtilizationPercent);
    }

    [Fact]
    public void all_three_counters_are_registered()
    {
        var reader = new FakeCpuCounterReader();
        using var source = new CpuMetricSource(reader, MaxMhz);

        Assert.Equal(
            [CpuMetricSource.TimePath, CpuMetricSource.UtilityPath, CpuMetricSource.PerformancePath],
            reader.RegistrationAttempts);
    }

    [Fact]
    public async Task startup_and_reset_report_missing_then_warmup_then_value()
    {
        var reader = new FakeCpuCounterReader();
        reader.Set(CpuMetricSource.TimePath, 60);
        reader.Set(CpuMetricSource.UtilityPath, 15);
        reader.Set(CpuMetricSource.PerformancePath, 25);
        using var source = new CpuMetricSource(reader, MaxMhz);

        await AssertCollectFailureThenWarmupThenValue(source, reader);
        source.ResetBaseline();
        await AssertCollectFailureThenWarmupThenValue(source, reader);
    }

    [Fact]
    public async Task frequency_is_estimated_from_performance_and_max_mhz()
    {
        var reader = new FakeCpuCounterReader();
        reader.Set(CpuMetricSource.TimePath, 50);
        reader.Set(CpuMetricSource.PerformancePath, 25);
        using var source = new CpuMetricSource(reader, MaxMhz);

        await source.SampleAsync(default);
        CpuSnapshot snapshot = await source.SampleAsync(default);

        Assert.Equal(MetricStatus.Ok, snapshot.FrequencyStatus);
        Assert.Equal(1000, snapshot.FrequencyMhz);
        Assert.True(snapshot.FrequencyIsEstimate);
    }

    [Fact]
    public async Task unknown_max_mhz_makes_frequency_unavailable()
    {
        var reader = new FakeCpuCounterReader();
        reader.Set(CpuMetricSource.TimePath, 50);
        reader.Set(CpuMetricSource.PerformancePath, 25);
        using var source = new CpuMetricSource(reader, maxMhz: 0);

        await source.SampleAsync(default);
        CpuSnapshot snapshot = await source.SampleAsync(default);

        Assert.Equal(MetricStatus.Unavailable, snapshot.FrequencyStatus);
        Assert.True(double.IsNaN(snapshot.FrequencyMhz));
        Assert.Equal(MetricStatus.Ok, snapshot.UtilizationStatus);
    }

    [Fact]
    public void dispose_releases_reader()
    {
        var reader = new FakeCpuCounterReader();
        var source = new CpuMetricSource(reader, MaxMhz);

        source.Dispose();

        Assert.True(reader.Disposed);
    }

    [Fact]
    public async Task logs_only_initial_fallback_and_source_changes_in_each_baseline()
    {
        var reader = new FakeCpuCounterReader();
        var events = new List<CpuUtilizationSource>();
        using var source = new CpuMetricSource(reader, MaxMhz, events.Add);
        for (int baseline = 0; baseline < 2; baseline++)
        {
            source.ResetBaseline();
            events.Clear();
            reader.Set(CpuMetricSource.TimePath, null);
            reader.Set(CpuMetricSource.UtilityPath, 25);
            reader.CollectSucceeds = false;
            await source.SampleAsync(default);
            reader.CollectSucceeds = true;
            await source.SampleAsync(default); // Warm-up
            await source.SampleAsync(default);
            await source.SampleAsync(default);
            reader.CollectSucceeds = false;
            await source.SampleAsync(default);
            reader.CollectSucceeds = true;
            reader.Set(CpuMetricSource.UtilityPath, null);
            await source.SampleAsync(default);
            reader.Set(CpuMetricSource.UtilityPath, 25);
            await source.SampleAsync(default);
            reader.Set(CpuMetricSource.TimePath, 100);
            await source.SampleAsync(default);
            Assert.Equal([CpuUtilizationSource.ProcessorUtility, CpuUtilizationSource.None,
                CpuUtilizationSource.ProcessorUtility, CpuUtilizationSource.ProcessorTime], events);
        }
        source.ResetBaseline();
        events.Clear();
        await source.SampleAsync(default);
        await source.SampleAsync(default);
        Assert.Empty(events);
    }

    private static async Task AssertCollectFailureThenWarmupThenValue(CpuMetricSource source, FakeCpuCounterReader reader)
    {
        reader.CollectSucceeds = false;
        CpuSnapshot missing = await source.SampleAsync(default);
        Assert.Equal(MetricStatus.Unavailable, missing.UtilizationStatus);
        Assert.Equal(MetricStatus.Unavailable, missing.FrequencyStatus);
        Assert.Null(missing.RawUtilizationPercent);

        reader.CollectSucceeds = true;
        CpuSnapshot warmup = await source.SampleAsync(default);
        Assert.Equal(MetricStatus.WarmingUp, warmup.UtilizationStatus);
        Assert.Equal(MetricStatus.WarmingUp, warmup.FrequencyStatus);

        CpuSnapshot value = await source.SampleAsync(default);
        Assert.Equal(MetricStatus.Ok, value.UtilizationStatus);
        Assert.Equal(60, value.UtilizationPercent);
        Assert.Equal(1000, value.FrequencyMhz);
    }

    private sealed class FakeCpuCounterReader : ICpuCounterReader
    {
        private readonly Dictionary<string, double?> _values = new(StringComparer.Ordinal);
        private readonly HashSet<string> _failedRegistrations = new(StringComparer.Ordinal);
        private readonly HashSet<string> _registered = new(StringComparer.Ordinal);

        public List<string> RegistrationAttempts { get; } = [];

        public bool CollectSucceeds { get; set; } = true;

        public bool Disposed { get; private set; }

        public void Set(string path, double? value) => _values[path] = value;

        public void FailRegistration(string path) => _failedRegistrations.Add(path);

        public bool TryAddCounter(string englishPath)
        {
            RegistrationAttempts.Add(englishPath);
            if (_failedRegistrations.Contains(englishPath))
            {
                return false;
            }
            _registered.Add(englishPath);
            return true;
        }

        public bool Collect() => CollectSucceeds;

        public bool TryGetDouble(string englishPath, out double value)
        {
            value = double.NaN;
            if (!_registered.Contains(englishPath)
                || !_values.TryGetValue(englishPath, out double? stored)
                || stored is null)
            {
                return false;
            }
            value = stored.Value;
            return true;
        }

        public void Dispose() => Disposed = true;
    }
}
