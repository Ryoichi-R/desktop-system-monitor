using DesktopSystemMonitor.Core.Metrics;

namespace DesktopSystemMonitor.Windows.Cpu;

/// <summary>Identifies the PDH series chosen for the displayed CPU utilization.</summary>
internal enum CpuUtilizationSource
{
    None,
    ProcessorTime,
    ProcessorUtility,
}

/// <summary>Result of <see cref="CpuUtilizationSelector.Select"/>.</summary>
internal readonly record struct CpuUtilizationSelection(
    MetricStatus Status,
    double Raw,
    CpuUtilizationSource Source);

/// <summary>
/// Chooses the CPU utilization series without touching PDH. <c>% Processor Time</c>
/// (share of non-idle time) is primary; <c>% Processor Utility</c> (work relative to
/// the nominal frequency) is only a fallback. A series is usable only when it was
/// read and its value is finite, even if the reader already rejected non-finite data.
/// </summary>
internal static class CpuUtilizationSelector
{
    public static CpuUtilizationSelection Select(bool hasTime, double time, bool hasUtility, double utility)
    {
        if (hasTime && double.IsFinite(time))
        {
            return new(MetricStatus.Ok, time, CpuUtilizationSource.ProcessorTime);
        }
        if (hasUtility && double.IsFinite(utility))
        {
            return new(MetricStatus.Ok, utility, CpuUtilizationSource.ProcessorUtility);
        }
        return new(MetricStatus.Unavailable, double.NaN, CpuUtilizationSource.None);
    }
}
