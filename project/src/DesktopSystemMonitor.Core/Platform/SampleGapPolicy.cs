namespace DesktopSystemMonitor.Core.Platform;

public static class SampleGapPolicy
{
    public const double MinimumSeconds = 3;
    public const double MaximumIntervalSeconds = 5;
    // One skipped timer tick still has a full second of scheduling margin.
    public const double SkippedTickMarginSeconds = 1;
    public const double MaximumSeconds = 2 * MaximumIntervalSeconds + SkippedTickMarginSeconds;

    // Rates over a shorter window are dominated by counter resolution and
    // bursts. Off-schedule requests inside it reuse the previous result.
    public const double MinimumRateWindowSeconds = 0.4;

    public static double AllowedSeconds(double previousInterval, double currentInterval) =>
        Math.Max(MinimumSeconds, 2 * Math.Max(previousInterval, currentInterval) + SkippedTickMarginSeconds);

    public static bool IsDiscontinuous(double elapsed, TimeSpan wallElapsed, double allowedSeconds) =>
        elapsed <= 0 || elapsed > allowedSeconds || wallElapsed < TimeSpan.Zero || wallElapsed.TotalSeconds > allowedSeconds;

    public static bool IsTooShortForRate(double elapsed, TimeSpan wallElapsed) =>
        elapsed > 0 && elapsed < MinimumRateWindowSeconds &&
        wallElapsed >= TimeSpan.Zero && wallElapsed.TotalSeconds < MinimumRateWindowSeconds;
}
