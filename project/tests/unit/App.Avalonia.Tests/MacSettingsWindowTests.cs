using Avalonia;
using Avalonia.Controls;
using DesktopSystemMonitor.Core.Formatting;
using Avalonia.Input.Platform;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using DesktopSystemMonitor.App;
using DesktopSystemMonitor.Core.Settings;
using Xunit;

namespace DesktopSystemMonitor.App.Avalonia.Tests;

public sealed class MacSettingsWindowTests
{
    [AvaloniaFact]
    public async Task Interval_Rejects_Invalid_Input_And_Final_Changes_Survive_Exit()
    {
        var store = new MemorySettingsStore();
        await using (var monitor = new AvaloniaMainWindow())
        {
            monitor.EnableSettings(store);
            var dialog = new MacSettingsWindow(monitor);
            dialog.NetworkPeakInput.Value = 10;
            foreach (var seconds in new[] { 0.5, 0.75, 1, 3.5, 5 })
            {
                dialog.IntervalInput.Text = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                dialog.CommitInterval();
                Assert.Equal(seconds, monitor.Settings.SamplingIntervalSeconds);
                Assert.Equal(seconds > 2.5, dialog.PeakWarning.IsVisible);
            }
            foreach (string invalid in new[] { "", "0,75", "NaN", "Infinity", "0.49", "5.01" })
            {
                dialog.IntervalInput.Text = invalid;
                dialog.CommitInterval();
                Assert.True(dialog.IntervalError.IsVisible);
                Assert.Equal(5, monitor.Settings.SamplingIntervalSeconds);
            }
            dialog.UnitInput.SelectedIndex = 2;
            monitor.SetVisibleRows(false, false, false, true);
            Assert.False(dialog.Rows[3].IsEnabled);
            Assert.True(dialog.Rows[0].IsEnabled);
            dialog.Close();
        }
        Assert.Equal(5, store.Settings.SamplingIntervalSeconds);
        Assert.Equal(RateUnitSystem.FixedKilobitsPerSecond, store.Settings.Unit);
        Assert.Equal(1, store.Settings.RowCount);
    }

    [AvaloniaFact]
    public async Task Row_Combinations_Keep_Preferred_Position_At_All_Scales()
    {
        var store = new MemorySettingsStore { Settings = new() { X = 10, Y = 390 } };
        await using var window = new AvaloniaMainWindow();
        window.EnableSettings(store);
        var area = new PixelRect(0, 0, 600, 500);
        foreach (var mode in new[] { WidgetDisplayMode.Standard, WidgetDisplayMode.Reduced })
            foreach (double scale in new[] { 0.5, 1, 1.5 })
            {
                window.SetDisplayMode(mode);
                window.SetWidgetScale(scale);
                bool reduced = mode == WidgetDisplayMode.Reduced;
                for (int mask = 15; mask >= 1; mask--)
                {
                    bool network = (mask & 8) != 0;
                    window.SetVisibleRows((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, network);
                    int count = System.Numerics.BitOperations.PopCount((uint)mask);
                    double height = (12 + 52 * count + (network && reduced ? 16 : 0)) * scale;
                    Assert.Equal(height, window.Height);
                    Assert.Equal((reduced ? 150 : 280) * scale, window.Width);
                    window.RestorePosition(area, 1);
                    Assert.Equal(Math.Min(390, 500 - (int)Math.Ceiling(height)), window.Position.Y);
                    Assert.Equal(390, window.Settings.Y);
                }
            }
    }

    [AvaloniaFact]
    public async Task Settings_Changes_Apply_Persist_And_Restore()
    {
        var store = new MemorySettingsStore();
        await using var monitor = new AvaloniaMainWindow();
        monitor.EnableSettings(store);
        var dialog = new MacSettingsWindow(monitor);
        dialog.ScaleInput.Value = 87;
        dialog.DisplayModeInput.SelectedIndex = 1;
        dialog.LayerInput.SelectedIndex = 1;
        Assert.True(monitor.Topmost);
        dialog.LayerInput.SelectedIndex = 2;
        Assert.False(monitor.Topmost);
        Assert.True(monitor.DesktopLayer);
        dialog.ClickThroughInput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.FullScreenInput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.CpuPeakInput.Value = 20;
        dialog.NetworkPeakInput.Value = 30;
        await using var restored = new AvaloniaMainWindow();
        restored.EnableSettings(store);
        Assert.Equal(0.87, restored.WidgetScale);
        Assert.Equal(WidgetDisplayMode.Reduced, restored.DisplayMode);
        Assert.True(restored.DesktopLayer);
        Assert.True(restored.ClickThrough);
        Assert.False(restored.HideWhenFullScreen);
        Assert.Equal(20, restored.CpuPeakWindowSeconds);
        Assert.Equal(30, restored.NetworkPeakWindowSeconds);
        dialog.LayerInput.SelectedIndex = 0;
        Assert.False(monitor.DesktopLayer);
        Assert.False(monitor.Topmost);
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task Menu_Changes_Update_Open_Settings_And_Failures_Are_Visible()
    {
        await using var monitor = new AvaloniaMainWindow();
        monitor.EnableSettings(new FailingStore());
        var dialog = new MacSettingsWindow(monitor);
        monitor.SetWidgetScale(1.25);
        Assert.Equal(125m, dialog.ScaleInput.Value);
        Assert.Contains("保存できません", dialog.StatusText.Text);
        dialog.StartupInput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(dialog.StartupInput.IsChecked);
        Assert.Contains("自動起動を変更できません", dialog.StatusText.Text);
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task Settings_Window_Is_Reused_And_Closes_With_Monitor()
    {
        await using var monitor = new AvaloniaMainWindow();
        monitor.Show();
        monitor.ShowSettings();
        var first = monitor.SettingsWindow;
        Assert.NotNull(first);
        monitor.ShowSettings();
        Assert.Same(first, monitor.SettingsWindow);
        first.Close();
        Assert.Null(monitor.SettingsWindow);
        monitor.ShowSettings();
        Assert.NotSame(first, monitor.SettingsWindow);
        var second = monitor.SettingsWindow!;
        monitor.Close();
        Assert.False(second.IsVisible);
        Assert.Null(monitor.SettingsWindow);
    }

    [AvaloniaFact]
    public async Task Context_Menu_Ends_With_Separated_Quit_And_Opens_Settings()
    {
        await using var monitor = new AvaloniaMainWindow();
        var menu = monitor.FindControl<Border>("WidgetBackground")!.ContextMenu!;
        Assert.IsType<Separator>(menu.Items[^2]);
        Assert.Equal("終了", Assert.IsType<MenuItem>(menu.Items[^1]).Header);
        var settings = Assert.IsType<MenuItem>(menu.Items[0]);
        Assert.Equal("設定…", settings.Header);
        settings.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(monitor.SettingsWindow!.IsVisible);
        monitor.SettingsWindow.Close();
    }

    [AvaloniaFact]
    public async Task Version_Information_And_Copy_Do_Not_Change_Settings()
    {
        var store = new MemorySettingsStore();
        await using var monitor = new AvaloniaMainWindow();
        monitor.EnableSettings(store);
        var before = store.Load();
        var dialog = new MacSettingsWindow(monitor);
        dialog.Show();
        Assert.Equal(BuildInformation.Current.CopyText, dialog.VersionInformationText.Text);
        dialog.CopyVersionInformationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { });
        Assert.Equal(BuildInformation.Current.CopyText, await dialog.Clipboard!.TryGetTextAsync());
        Assert.Equal("コピーしました。", dialog.CopyVersionInformationStatus.Text);
        Assert.Equal(before, store.Load());
        dialog.Close();
    }

    private sealed class FailingStore : IMacWidgetSettingsStore
    {
        public MacWidgetSettings Load() => new();
        public void Save(MacWidgetSettings settings) => throw new IOException("test");
    }
}
