using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DesktopSystemMonitor.App;
using DesktopSystemMonitor.Core.Platform;
using Xunit;
namespace DesktopSystemMonitor.App.Avalonia.Tests;

public sealed class ThermalDisplayTests
{
    [AvaloniaFact]
    public async Task Details_Display_And_Clear_In_Both_Layouts_And_Peak_Setting_Persists()
    {
        var store = new MemorySettingsStore();
        await using var window = new AvaloniaMainWindow();
        window.EnableSettings(store);
        window.SetCpuPeakWindow(20);
        window.UpdateThermalDetails(SensorHostMetrics.Empty with
        {
            CpuTemperatureCelsius = SensorHostMetricValue.Ok(42.5, 1),
            GpuTemperatureCelsius = SensorHostMetricValue.Ok(38, 1),
            GpuPowerWatts = SensorHostMetricValue.Ok(12.5, 1),
            CpuUtilizationPercent = SensorHostMetricValue.Ok(55, 1),
        }, DateTimeOffset.UtcNow);
        Assert.Equal("42.5°C*", window.FindControl<TextBlock>("CpuTemperatureText")!.Text);
        Assert.Equal("38.0°C*", window.FindControl<TextBlock>("ReducedGpuTemperatureText")!.Text);
        Assert.Equal("12.5 W", window.FindControl<TextBlock>("GpuPowerText")!.Text);
        Assert.Equal("20s max 55%", window.FindControl<TextBlock>("ReducedCpuPeakText")!.Text);
        Assert.Equal(20, store.Settings.CpuPeakWindowSeconds);
        window.UpdateThermalDetails(SensorHostMetrics.Empty, DateTimeOffset.UtcNow);
        Assert.Equal("N/A", window.FindControl<TextBlock>("CpuTemperatureText")!.Text);
        Assert.Equal("20s max --", window.FindControl<TextBlock>("CpuPeakText")!.Text);
        await using var restored = new AvaloniaMainWindow();
        restored.EnableSettings(store);
        Assert.Equal(20, restored.CpuPeakWindowSeconds);
    }

    [Fact]
    public void Cpu_Peak_Expires_And_Clears_After_Gap_Or_Invalid_Value()
    {
        var peak = new CpuPeakHistory();
        peak.SetWindow(10);
        var start = DateTimeOffset.UnixEpoch;
        peak.Update(SensorHostMetricValue.Ok(80, 1), start);
        for (int i = 1; i <= 10; i++) peak.Update(SensorHostMetricValue.Ok(10, i + 1), start.AddSeconds(i));
        Assert.Equal("10s max 80%", peak.Text);
        peak.Update(SensorHostMetricValue.Ok(10, 12), start.AddSeconds(11));
        Assert.Equal("10s max 10%", peak.Text);
        peak.Update(SensorHostMetricValue.Ok(5, 1), start.AddSeconds(20));
        Assert.Equal("10s max 5%", peak.Text);
        peak.Update(SensorHostMetricValue.Ok(double.NaN, 1), start.AddSeconds(21));
        Assert.Equal("10s max --", peak.Text);
        Assert.Throws<ArgumentOutOfRangeException>(() => peak.SetWindow(1));
        Assert.Equal("N/A", AvaloniaMainWindow.FormatDetail(SensorHostMetricValue.Ok(500, 1), true));
    }

    [AvaloniaFact]
    public async Task Brief_Cpu_Warmup_Keeps_The_Peak_In_Both_Layouts()
    {
        await using var window = new AvaloniaMainWindow();
        void Update(double seconds, SensorHostMetricValue value) =>
            window.UpdateThermalDetails(SensorHostMetrics.Empty with { CpuUtilizationPercent = value },
                DateTimeOffset.UnixEpoch.AddSeconds(seconds));
        void AssertPeak(string text)
        {
            Assert.Equal(text, window.FindControl<TextBlock>("CpuPeakText")!.Text);
            Assert.Equal(text, window.FindControl<TextBlock>("ReducedCpuPeakText")!.Text);
        }

        Update(0, SensorHostMetricValue.Ok(92, 1));
        Update(0.5, SensorHostMetricValue.WarmingUp());
        AssertPeak("60s max 92%");
        Update(1, SensorHostMetricValue.Ok(4, 2));
        AssertPeak("60s max 92%");
        for (int i = 2; i <= 5; i++) Update(i, SensorHostMetricValue.WarmingUp());
        AssertPeak("60s max --");
    }

    [Fact]
    public void Cpu_Peak_Expires_During_Warmup_And_Resets_On_Clock_Reversal()
    {
        var peak = new CpuPeakHistory();
        peak.SetWindow(10);
        var start = DateTimeOffset.UnixEpoch;
        peak.Update(SensorHostMetricValue.Ok(80, 1), start);
        for (int i = 1; i <= 10; i++) peak.Update(SensorHostMetricValue.Ok(10, i + 1), start.AddSeconds(i));
        peak.Update(SensorHostMetricValue.WarmingUp(), start.AddSeconds(11));
        Assert.Equal("10s max 10%", peak.Text);
        peak.Update(SensorHostMetricValue.WarmingUp(), start.AddSeconds(10));
        Assert.Equal("10s max --", peak.Text);
    }
    [Fact]
    public void Cached_Cpu_Response_Does_Not_Delay_Expiry_Or_Restart_The_Gap_Timer()
    {
        var peak = new CpuPeakHistory();
        peak.SetWindow(10);
        var start = DateTimeOffset.UnixEpoch;
        var high = SensorHostMetricValue.Ok(90, 1);
        peak.Update(high, start, 10);
        peak.Update(high, start.AddSeconds(0.3), 10);
        var low = SensorHostMetricValue.Ok(5, 2);
        peak.Update(low, start.AddSeconds(5.05), 10);
        Assert.Equal("10s max 90%", peak.Text);
        peak.Update(SensorHostMetricValue.Ok(5, 3), start.AddSeconds(10.1), 10);
        Assert.Equal("10s max 5%", peak.Text);

        peak.Update(high, start.AddSeconds(20), 3);
        peak.Update(high, start.AddSeconds(20.3), 3);
        peak.Update(SensorHostMetricValue.WarmingUp(), start.AddSeconds(23.1), 3);
        Assert.Equal("10s max --", peak.Text);
    }
}
