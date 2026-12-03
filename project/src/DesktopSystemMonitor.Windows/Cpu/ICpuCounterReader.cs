using DesktopSystemMonitor.Windows.Pdh;

namespace DesktopSystemMonitor.Windows.Cpu;

/// <summary>PDH access used by <see cref="CpuMetricSource"/>; replaceable in tests.</summary>
internal interface ICpuCounterReader : IDisposable
{
    bool TryAddCounter(string englishPath);

    bool Collect();

    bool TryGetDouble(string englishPath, out double value);
}

/// <summary>Production reader backed by a single <see cref="PdhQuery"/>.</summary>
internal sealed class PdhCpuCounterReader : ICpuCounterReader
{
    private readonly PdhQuery _query = new();

    public bool TryAddCounter(string englishPath) => _query.TryAddCounter(englishPath);

    public bool Collect() => _query.Collect();

    public bool TryGetDouble(string englishPath, out double value) => _query.TryGetDouble(englishPath, out value);

    public void Dispose() => _query.Dispose();
}
