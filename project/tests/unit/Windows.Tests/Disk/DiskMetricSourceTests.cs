using DesktopSystemMonitor.Core.Metrics;
using DesktopSystemMonitor.Windows.Disk;
using DesktopSystemMonitor.Windows.Pdh;
using Xunit;

namespace DesktopSystemMonitor.Windows.Tests.Disk;

public sealed class DiskMetricSourceTests
{
    private static readonly ExpandedCounter[] DiskZeroPaths = [new(@"\PhysicalDisk(0 C:)\% Idle Time", @"\物理ディスク(0 C:)\アイドル時間", "0 C:")];

    [Fact]
    public async Task switching_disks_while_reading_keeps_values_and_label_together()
    {
        using var reading = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var switching = new ManualResetEventSlim();
        var first = new FakeQuery
        {
            Read = 111,
            BeforeWriteRead = () =>
        {
            reading.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }
        };
        var second = new FakeQuery { Read = 222 };
        var queries = new Queue<IDiskCounterQuery>([first, second]);
        using var source = new DiskMetricSource(new FakeResolver(SystemDiskResolution.Success(0)),
            () => [DiskZeroPaths[0], new(@"\PhysicalDisk(1)\% Idle Time", @"\PhysicalDisk(1)\% Idle Time", "1")],
            queries.Dequeue, new ManualMetricClock());
        source.SetEnabled(true, 0);
        await source.SampleAsync(default);
        var sample = Task.Run(async () => await source.SampleAsync(default));
        Assert.True(reading.Wait(TimeSpan.FromSeconds(5)));
        var change = Task.Run(() => { switching.Set(); source.SetEnabled(true, 1); });
        try
        {
            Assert.True(switching.Wait(TimeSpan.FromSeconds(5)));
            await Task.WhenAny(change, Task.Delay(250));
        }
        finally { resume.Set(); }
        var old = await sample;
        await change;
        Assert.Equal(0, old.SelectedDiskNumber);
        Assert.Equal(111, old.ReadBytesPerSecond);
        Assert.Equal(MetricStatus.WarmingUp, (await source.SampleAsync(default)).Status);
        var current = await source.SampleAsync(default);
        Assert.Equal(1, current.SelectedDiskNumber);
        Assert.Equal(222, current.ReadBytesPerSecond);
    }

    [Fact]
    public async Task samples_selected_disk_after_warmup()
    {
        var query = new FakeQuery { Idle = 25, Read = 1_024, Write = 2_048 };
        using var source = CreateSource(() => query);
        source.SetEnabled(true, 0);

        DiskSnapshot warmup = await source.SampleAsync(default);
        DiskSnapshot result = await source.SampleAsync(default);

        Assert.Equal(MetricStatus.WarmingUp, warmup.Status);
        Assert.Equal(MetricStatus.Ok, result.Status);
        Assert.Equal(75, result.ActivePercent);
        Assert.Equal(1_024, result.ReadBytesPerSecond);
        Assert.Equal(2_048, result.WriteBytesPerSecond);
        Assert.Equal(3, query.AddedPaths.Count);
    }

    [Fact]
    public async Task rebuilds_query_after_collect_failure()
    {
        var failed = new FakeQuery { CollectResult = false };
        var recovered = new FakeQuery { Idle = 90, Read = 10, Write = 20 };
        var queries = new Queue<FakeQuery>([failed, recovered]);
        using var source = CreateSource(() => queries.Dequeue());
        source.SetEnabled(true, 0);

        DiskSnapshot unavailable = await source.SampleAsync(default);
        DiskSnapshot warmup = await source.SampleAsync(default);
        DiskSnapshot result = await source.SampleAsync(default);

        Assert.Equal(MetricStatus.Unavailable, unavailable.Status);
        Assert.Equal(DiskAvailabilityReason.CollectionFailed, unavailable.AvailabilityReason);
        Assert.True(failed.Disposed);
        Assert.Equal(MetricStatus.WarmingUp, warmup.Status);
        Assert.Equal(MetricStatus.Ok, result.Status);
        Assert.Equal(10, result.ActivePercent);
    }

    [Fact]
    public async Task does_not_rebuild_faster_than_the_retry_interval_when_collect_keeps_failing()
    {
        // Every rebuilt query still fails to Collect(), simulating a flaky
        // counter rather than a query handle that is simply broken.
        var clock = new ManualMetricClock();
        int queriesCreated = 0;
        using var source = new DiskMetricSource(
            new FakeResolver(SystemDiskResolution.Success(0)),
            () => DiskZeroPaths,
            () =>
            {
                queriesCreated++;
                return new FakeQuery { CollectResult = false };
            },
            clock);
        source.SetEnabled(true, 0);
        Assert.Equal(1, queriesCreated);

        // First observed failure recovers immediately, same as
        // rebuilds_query_after_collect_failure.
        await source.SampleAsync(default);
        Assert.Equal(2, queriesCreated);

        // A second failure moments later must not trigger another rebuild.
        await source.SampleAsync(default);
        Assert.Equal(2, queriesCreated);

        // Once the retry interval has elapsed, a further failure may rebuild again.
        clock.UtcNow = clock.UtcNow.AddHours(-1);
        clock.Elapsed = TimeSpan.FromSeconds(5);
        await source.SampleAsync(default);

        Assert.Equal(3, queriesCreated);
    }

    [Fact]
    public async Task retries_wildcard_expansion_after_delay()
    {
        var clock = new ManualMetricClock();
        int expansions = 0;
        var query = new FakeQuery();
        using var source = new DiskMetricSource(
            new FakeResolver(SystemDiskResolution.Success(0)),
            () => ++expansions == 1 ? [] : DiskZeroPaths,
            () => query,
            clock);
        source.SetEnabled(true, 0);

        await source.SampleAsync(default);
        clock.UtcNow = clock.UtcNow.AddHours(-1);
        clock.Elapsed = TimeSpan.FromSeconds(4);
        await source.SampleAsync(default);
        Assert.Equal(1, expansions);

        clock.Elapsed += TimeSpan.FromSeconds(1);
        DiskSnapshot result = await source.SampleAsync(default);

        Assert.Equal(2, expansions);
        Assert.Equal(MetricStatus.WarmingUp, result.Status);
    }

    [Fact]
    public async Task preserves_multi_extent_resolution_reason()
    {
        using var source = new DiskMetricSource(
            new FakeResolver(SystemDiskResolution.Failed(DiskAvailabilityReason.SystemVolumeSpansMultipleDisks)),
            () => DiskZeroPaths,
            () => new FakeQuery(),
            new ManualMetricClock());
        source.SetEnabled(true, null);

        DiskSnapshot result = await source.SampleAsync(default);

        Assert.Equal(MetricStatus.Unavailable, result.Status);
        Assert.Equal(DiskAvailabilityReason.SystemVolumeSpansMultipleDisks, result.AvailabilityReason);
    }

    [Fact]
    public async Task classifies_pdh_enumeration_failure()
    {
        using var source = new DiskMetricSource(
            new FakeResolver(SystemDiskResolution.Success(0)),
            () => throw new InvalidOperationException("PDH unavailable"),
            () => new FakeQuery(),
            new ManualMetricClock());
        source.SetEnabled(true, null);

        DiskSnapshot result = await source.SampleAsync(default);

        Assert.Equal(DiskAvailabilityReason.PdhEnumerationFailed, result.AvailabilityReason);
    }

    [Fact]
    public async Task classifies_counter_open_and_read_failures()
    {
        using var openFailure = CreateSource(() => new FakeQuery { AddCounterResult = false });
        openFailure.SetEnabled(true, 0);
        DiskSnapshot openResult = await openFailure.SampleAsync(default);

        using var readFailure = CreateSource(() => new FakeQuery { ReadResult = false });
        readFailure.SetEnabled(true, 0);
        _ = await readFailure.SampleAsync(default);
        DiskSnapshot readResult = await readFailure.SampleAsync(default);

        Assert.Equal(DiskAvailabilityReason.CounterOpenFailed, openResult.AvailabilityReason);
        Assert.Equal(DiskAvailabilityReason.CounterReadFailed, readResult.AvailabilityReason);
    }

    [Fact]
    public async Task classifies_exceptions_at_resolver_counter_open_collect_and_read_boundaries()
    {
        using var resolverFailure = new DiskMetricSource(
            new ThrowingResolver(),
            () => DiskZeroPaths,
            () => new FakeQuery(),
            new ManualMetricClock());
        resolverFailure.SetEnabled(true, null);
        DiskSnapshot resolverResult = await resolverFailure.SampleAsync(default);

        using var openFailure = CreateSource(() => throw new InvalidOperationException("open"));
        openFailure.SetEnabled(true, 0);
        DiskSnapshot openResult = await openFailure.SampleAsync(default);

        using var collectFailure = CreateSource(() => new FakeQuery { ThrowOnCollect = true });
        collectFailure.SetEnabled(true, 0);
        DiskSnapshot collectResult = await collectFailure.SampleAsync(default);

        using var readFailure = CreateSource(() => new FakeQuery { ThrowOnRead = true });
        readFailure.SetEnabled(true, 0);
        _ = await readFailure.SampleAsync(default);
        DiskSnapshot readResult = await readFailure.SampleAsync(default);

        Assert.Equal(DiskAvailabilityReason.SystemDiskResolveFailed, resolverResult.AvailabilityReason);
        Assert.Equal(DiskAvailabilityReason.CounterOpenFailed, openResult.AvailabilityReason);
        Assert.Equal(DiskAvailabilityReason.CollectionFailed, collectResult.AvailabilityReason);
        Assert.Equal(DiskAvailabilityReason.CounterReadFailed, readResult.AvailabilityReason);
    }

    [Fact]
    public async Task disabled_source_does_not_create_or_collect_a_query()
    {
        int created = 0;
        using var source = CreateSource(() =>
        {
            created++;
            return new FakeQuery();
        });

        DiskSnapshot result = await source.SampleAsync(default);

        Assert.Equal(MetricStatus.Unavailable, result.Status);
        Assert.Equal(0, created);
    }

    private static DiskMetricSource CreateSource(Func<IDiskCounterQuery> queryFactory) => new(
        new FakeResolver(SystemDiskResolution.Success(0)),
        () => DiskZeroPaths,
        queryFactory,
        new ManualMetricClock());

    private sealed class FakeResolver(SystemDiskResolution result) : IVolumeDiskResolver
    {
        public SystemDiskResolution ResolveSystemDisk() => result;
    }

    private sealed class ThrowingResolver : IVolumeDiskResolver
    {
        public SystemDiskResolution ResolveSystemDisk() => throw new InvalidOperationException("resolve");
    }

    private sealed class FakeQuery : IDiskCounterQuery
    {
        public bool CollectResult { get; init; } = true;
        public bool AddCounterResult { get; init; } = true;
        public bool ReadResult { get; init; } = true;
        public bool ThrowOnCollect { get; init; }
        public bool ThrowOnRead { get; init; }
        public double Idle { get; init; }
        public double Read { get; init; }
        public double Write { get; init; }
        public Action? BeforeWriteRead { get; init; }
        public List<string> AddedPaths { get; } = [];
        public bool Disposed { get; private set; }

        public bool TryAddCounter(ExpandedCounter counter) => TryAddCounter(counter.EnglishPath);

        public bool TryAddCounter(string path)
        {
            AddedPaths.Add(path);
            return AddCounterResult;
        }

        public bool Collect() => ThrowOnCollect ? throw new InvalidOperationException("collect") : CollectResult;

        public bool TryGetDouble(string path, out double value)
        {
            if (path.EndsWith("Disk Write Bytes/sec", StringComparison.Ordinal)) BeforeWriteRead?.Invoke();
            if (ThrowOnRead)
            {
                throw new InvalidOperationException("read");
            }
            value = path.EndsWith("% Idle Time", StringComparison.Ordinal) ? Idle
                : path.EndsWith("Disk Read Bytes/sec", StringComparison.Ordinal) ? Read
                : Write;
            return ReadResult;
        }

        public void Dispose() => Disposed = true;
    }
}
