using DesktopSystemMonitor.Core.Metrics;
using DesktopSystemMonitor.Core.Utility;
using DesktopSystemMonitor.Windows.Gpu;
using DesktopSystemMonitor.Windows.Pdh;
using Xunit;

namespace DesktopSystemMonitor.Windows.Tests.Gpu;

public sealed class GpuMetricSourceBaselineTests
{
    private const string EngineWildcard = @"\GPU Engine(*)\Utilization Percentage";
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task new_engine_instance_does_not_put_the_whole_gpu_back_into_warmup()
    {
        var clock = new FakeClock(Start);
        var query = new FakeQuery();
        var engines = new List<ExpandedCounter> { Engine(pid: 1, engine: 0, type: "3D") };
        query.Values[engines[0].EnglishPath] = 40;
        using GpuMetricSource source = Create(clock, query, () => engines);

        Assert.Equal(MetricStatus.WarmingUp, (await source.SampleAsync(default)).OverallStatus);
        Assert.Equal(40, Utilization(await source.SampleAsync(default)));

        ExpandedCounter copy = Engine(pid: 2, engine: 1, type: "Copy");
        engines.Add(copy);
        query.Values[copy.EnglishPath] = 70;
        clock.UtcNow = Start.AddSeconds(5);

        GpuSnapshot afterAdd = await source.SampleAsync(default);
        Assert.Equal(MetricStatus.Ok, afterAdd.OverallStatus);
        Assert.Equal(40, Utilization(afterAdd));

        GpuSnapshot next = await source.SampleAsync(default);
        Assert.Equal(70, Utilization(next));
        Assert.Equal("Copy", next.DisplayAdapter!.BusiestEngineType);
    }

    [Fact]
    public async Task replacing_every_counter_still_warms_up_once()
    {
        var clock = new FakeClock(Start);
        var query = new FakeQuery();
        var engines = new List<ExpandedCounter> { Engine(pid: 1, engine: 0, type: "3D") };
        query.Values[engines[0].EnglishPath] = 40;
        using GpuMetricSource source = Create(clock, query, () => engines);
        _ = await source.SampleAsync(default);
        Assert.Equal(40, Utilization(await source.SampleAsync(default)));

        ExpandedCounter replacement = Engine(pid: 2, engine: 0, type: "3D");
        engines.Clear();
        engines.Add(replacement);
        query.Values[replacement.EnglishPath] = 60;
        clock.UtcNow = Start.AddSeconds(5);

        Assert.Equal(MetricStatus.WarmingUp, (await source.SampleAsync(default)).OverallStatus);
        Assert.Equal(60, Utilization(await source.SampleAsync(default)));
    }

    private static GpuMetricSource Create(FakeClock clock, FakeQuery query, Func<IReadOnlyList<ExpandedCounter>> engines) => new(
        TimeSpan.FromSeconds(5),
        [new DxgiAdapterInfo(1, "Test GPU", 1L << 30, 0, 0, false)],
        clock,
        wildcard => wildcard == EngineWildcard ? engines().ToArray() : [],
        () => query);

    private static double Utilization(GpuSnapshot snapshot)
    {
        Assert.Equal(MetricStatus.Ok, snapshot.OverallStatus);
        GpuAdapterSnapshot adapter = Assert.Single(snapshot.Adapters);
        Assert.Equal(MetricStatus.Ok, adapter.UtilizationStatus);
        return adapter.UtilizationPercent;
    }

    private static ExpandedCounter Engine(int pid, int engine, string type)
    {
        string instance = $"pid_{pid}_luid_0x00000000_0x00000001_phys_0_eng_{engine}_engtype_{type}";
        string path = $@"\GPU Engine({instance})\Utilization Percentage";
        return new ExpandedCounter(path, path, instance);
    }

    /// <summary>Models a PDH rate counter: readable only after two collects since it was added.</summary>
    private sealed class FakeQuery : IGpuCounterQuery
    {
        private readonly List<string> _paths = [];
        private readonly Dictionary<string, int> _collects = new(StringComparer.Ordinal);

        public Dictionary<string, double> Values { get; } = new(StringComparer.Ordinal);
        public IReadOnlyList<string> CounterPaths => _paths;

        public bool TryAddCounter(ExpandedCounter counter)
        {
            _paths.Add(counter.EnglishPath);
            _collects[counter.EnglishPath] = 0;
            return true;
        }

        public bool RemoveCounter(string englishPath)
        {
            _collects.Remove(englishPath);
            return _paths.Remove(englishPath);
        }

        public bool Collect()
        {
            foreach (string path in _paths)
            {
                _collects[path]++;
            }
            return true;
        }

        public bool TryGetDouble(string englishPath, out double value)
        {
            value = double.NaN;
            if (!_collects.TryGetValue(englishPath, out int collects) || collects < 2)
            {
                return false;
            }
            return Values.TryGetValue(englishPath, out value);
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public long GetTimestampTicks() => 0;
        public double TicksToSeconds(long deltaTicks) => 0;
    }
}
