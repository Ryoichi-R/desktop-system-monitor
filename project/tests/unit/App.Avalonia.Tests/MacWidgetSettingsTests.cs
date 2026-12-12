using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using DesktopSystemMonitor.App;
using DesktopSystemMonitor.Core.Platform;
using DesktopSystemMonitor.Core.Settings;
using Xunit;

namespace DesktopSystemMonitor.App.Avalonia.Tests;

internal sealed class MemorySettingsStore : IMacWidgetSettingsStore
{
    internal MacWidgetSettings Settings = new();
    internal bool FailLoad, FailSave, FailSerialization;
    internal int Saves;
    public MacWidgetSettings Load() => FailLoad ? throw new InvalidDataException("test") : Settings;
    public void Save(MacWidgetSettings settings)
    {
        if (FailSave) throw new IOException("test");
        if (FailSerialization) throw new System.Text.Json.JsonException("test");
        Settings = settings;
        Saves++;
    }
}

public sealed class MacWidgetSettingsTests
{
    [Theory]
    [InlineData(double.NaN, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    [InlineData(-1, 0.5)]
    [InlineData(7, 5)]
    public void Invalid_Measurements_And_Empty_Layout_Recover(double interval, double expected)
    {
        var settings = new MacWidgetSettings
        {
            NetworkUnitSystem = "unknown",
            SamplingIntervalSeconds = interval,
            ShowCpuMetrics = false,
            ShowGpuMetrics = false,
            ShowNetworkMetrics = false,
            ShowMemoryMetrics = false,
        }.Normalize();
        Assert.Equal("DecimalBytes", settings.NetworkUnitSystem);
        Assert.Equal(expected, settings.SamplingIntervalSeconds);
        Assert.Equal(4, settings.RowCount);
    }

    [Theory]
    [InlineData("decimalbits", "DecimalBits")]
    [InlineData("FIXEDKILOBITSPERSECOND", "FixedKilobitsPerSecond")]
    [InlineData("1", "DecimalBytes")]
    public void Network_unit_names_are_case_insensitive(string saved, string expected)
    {
        Assert.Equal(expected, new MacWidgetSettings { NetworkUnitSystem = saved }.Normalize().NetworkUnitSystem);
    }

    [Fact]
    public void Version_two_round_trips_and_new_settings_start_at_version_two()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            Assert.Equal(2, new MacWidgetSettings().Version);
            File.WriteAllText(path, """{"Version":2,"SamplingIntervalSeconds":2.5,"ShowMemoryMetrics":false}""");
            var store = new MacWidgetSettingsStore(path);
            var loaded = store.Load();
            Assert.Equal(2.5, loaded.SamplingIntervalSeconds);
            Assert.False(loaded.ShowMemoryMetrics);
            store.Save(loaded with { Scale = 1.25 });
            Assert.Equal(1.25, store.Load().Scale);
            Assert.Throws<InvalidDataException>(() => store.Save(loaded with { Version = 3 }));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    public void future_backup_survives_load_and_repeated_save_attempts(string? primary)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            if (primary != null) File.WriteAllText(path, primary);
            const string future = """{"Version":3,"NewUserSetting":"keep"}""";
            File.WriteAllText(path + ".bak", future);
            var store = new MacWidgetSettingsStore(path);
            Assert.Equal(MacSettingsStatus.FutureVersion, store.Inspect().Status);
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Throws<IOException>(() => store.Save(new() { Scale = 0.8 }));
            Assert.Throws<IOException>(() => store.Save(new() { Scale = 0.9 }));
            Assert.Equal(future, File.ReadAllText(path + ".bak"));
            Assert.Equal(primary, File.Exists(path) ? File.ReadAllText(path) : null);
        }
        finally { directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task External_Changes_Survive_Both_Disposal_And_A_Conflicting_Edit()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            const string original = """{"Version":2,"Scale":0.75}""";
            const string external = """{"Version":2,"Scale":1.3,"UserValue":"new"}""";
            foreach (bool edit in new[] { false, true })
            {
                File.WriteAllText(path, original);
                await using (var window = new AvaloniaMainWindow())
                {
                    window.EnableSettings(new MacWidgetSettingsStore(path));
                    Assert.Equal(0.75, window.WidgetScale);
                    File.WriteAllText(path, external);
                    if (edit)
                    {
                        window.SetWidgetScale(1.25);
                        Assert.Contains("再起動", window.SettingsMessage);
                    }
                }
                Assert.Equal(external, File.ReadAllText(path));
                Assert.False(File.Exists(path + ".bak"));
            }
        }
        finally { directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Unedited_Current_Settings_Stay_Byte_Identical_But_Legacy_Settings_Migrate()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            const string current = """{"Version":2,"Scale":0.75}""";
            File.WriteAllText(path, current);
            await using (var window = new AvaloniaMainWindow())
                window.EnableSettings(new MacWidgetSettingsStore(path));
            Assert.Equal(current, File.ReadAllText(path));
            Assert.False(File.Exists(path + ".bak"));

            const string legacy = """{"Version":1,"Scale":0.75}""";
            File.WriteAllText(path, legacy);
            await using (var window = new AvaloniaMainWindow())
                window.EnableSettings(new MacWidgetSettingsStore(path));
            Assert.Contains("\"Version\":2", File.ReadAllText(path));
            Assert.Equal(legacy, File.ReadAllText(path + ".bak"));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(65535)]
    [InlineData(65536)]
    [InlineData(65537)]
    public void future_backups_near_the_size_limit_are_preserved(int length)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            var store = new MacWidgetSettingsStore(path);
            store.Save(new() { Scale = 0.75 });
            const string prefix = "{\"Version\":3,\"Data\":\"";
            string future = prefix + new string('a', length - prefix.Length - 2) + "\"}";
            File.WriteAllText(path + ".bak", future);
            Assert.Equal(length, new FileInfo(path + ".bak").Length);
            store.Save(store.Load() with { Scale = 1.25 });
            store.Save(store.Load() with { Scale = 0.9 });
            Assert.Equal(0.9, store.Load().Scale);
            Assert.Equal(future, File.ReadAllText(path + ".bak"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void duplicate_version_cannot_hide_a_future_version_in_either_file()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            var store = new MacWidgetSettingsStore(path);
            const string future = """{"Version":3,"UserValue":true,"Version":2}""";
            File.WriteAllText(path, future);
            Assert.Equal(MacSettingsStatus.FutureVersion, store.Inspect().Status);
            File.Move(path, path + ".bak");
            File.WriteAllText(path, """{"Version":2}""");
            store.Save(store.Load() with { Scale = 1.25 });
            Assert.Equal(future, File.ReadAllText(path + ".bak"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void utf8_extension_data_can_be_saved_without_expanding_beyond_the_size_limit()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            var store = new MacWidgetSettingsStore(path);
            string extra = new('日', 12000);
            string original = "{\"Version\":2,\"Scale\":0.8,\"Extra\":\"" + extra + "\"}";
            File.WriteAllText(path, original);
            store.Save(store.Load() with { Scale = 1.1 });
            var saved = store.Load();
            Assert.Equal(1.1, saved.Scale);
            Assert.Equal(extra, saved.AdditionalSettings!["Extra"].GetString());
            Assert.True(new FileInfo(path).Length <= 65536);
            Assert.Equal(original, File.ReadAllText(path + ".bak"));
        }
        finally { directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Oversized_Normalized_Settings_Are_Reported_Before_Edits_And_Not_Replaced()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            var store = new MacWidgetSettingsStore(path);
            string original = "{\"Version\":2,\"Extra\":\"" + new string('a', 65300) + "\"}";
            File.WriteAllText(path, original);
            Assert.True(new FileInfo(path).Length < 65536);
            Assert.Equal(MacSettingsStatus.TooLarge, store.Inspect().Status);
            await using (var window = new AvaloniaMainWindow())
            {
                window.EnableSettings(store);
                Assert.Contains("64 KiB", window.SettingsMessage);
                window.SetWidgetScale(1.25);
            }
            Assert.Equal(original, File.ReadAllText(path));
            Assert.False(File.Exists(path + ".bak"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void saving_a_valid_primary_preserves_a_future_backup()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            var store = new MacWidgetSettingsStore(path);
            store.Save(new() { Scale = 0.75 });
            const string future = """{"Version":3,"NewUserSetting":"keep"}""";
            File.WriteAllText(path + ".bak", future);
            store.Save(store.Load() with { Scale = 1.25 });
            Assert.Equal(1.25, store.Load().Scale);
            Assert.Equal(future, File.ReadAllText(path + ".bak"));
        }
        finally { directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Temporary_Display_Clamp_Preserves_Preferred_Position_And_Scale_Across_Restart()
    {
        var store = new MemorySettingsStore { Settings = new() { Scale = 0.75, X = 1640, Y = 30 } };
        await using (var first = new AvaloniaMainWindow())
        {
            first.EnableSettings(store);
            first.RestorePosition(new(0, 0, 1000, 800), 1);
            Assert.Equal(new PixelPoint(790, 30), first.Position);
        }
        Assert.Equal(1640, store.Settings.X);
        Assert.Equal(30, store.Settings.Y);
        await using var second = new AvaloniaMainWindow();
        second.EnableSettings(store);
        second.RestorePosition(new(0, 0, 2400, 1600), 1);
        Assert.Equal(new PixelPoint(1640, 30), second.Position);
        Assert.Equal(210, second.Width);
        Assert.Equal(165, second.Height);
        Assert.Equal(0.75, second.WidgetScale);
    }

    [AvaloniaFact]
    public async Task User_Move_Replaces_Preferred_Position_After_Automatic_Clamp()
    {
        var store = new MemorySettingsStore { Settings = new() { X = 1640, Y = 30 } };
        await using (var window = new AvaloniaMainWindow())
        {
            window.EnableSettings(store);
            window.RestorePosition(new(0, 0, 1000, 800), 1);
            window.Position = new(120, 80);
        }
        Assert.Equal(120, store.Settings.X);
        Assert.Equal(80, store.Settings.Y);
    }

    [AvaloniaFact]
    public async Task Settings_Survive_Window_Restart_And_Menus_Stay_In_Sync()
    {
        var store = new MemorySettingsStore();
        await using (var first = new AvaloniaMainWindow())
        {
            first.EnableSettings(store);
            first.Show();
            first.SetWidgetScale(1.5);
            first.ToggleTopmost();
            first.Position = new PixelPoint(80, 90);
        }
        await using var second = new AvaloniaMainWindow();
        second.EnableSettings(store);
        second.Show();
        Assert.Equal(1.5, second.WidgetScale);
        Assert.Equal(420, second.Width);
        Assert.True(second.Topmost);
        Assert.True(second.FindControl<MenuItem>("TopmostMenu")!.IsChecked);
        Assert.True(second.FindControl<MenuItem>("ScaleLargeMenu")!.IsChecked);
        Assert.NotNull(store.Settings.X);
    }

    [AvaloniaFact]
    public async Task Read_Failure_Preserves_Original_And_Write_Failure_Is_Visible_And_Retryable()
    {
        var store = new MemorySettingsStore { FailLoad = true };
        await using var window = new AvaloniaMainWindow();
        window.EnableSettings(store);
        window.SetWidgetScale(1.25);
        Assert.Equal(1, store.Settings.Scale);
        Assert.Contains("読み込めません", window.SettingsMessage);
        store.FailLoad = false;
        window.EnableSettings(store);
        store.FailSave = true;
        window.SetWidgetScale(1.5);
        Assert.Contains("保存できません", window.SettingsMessage);
        store.FailSave = false;
        window.ToggleTopmost();
        Assert.Contains("自動保存", window.SettingsMessage);
        Assert.Equal(1.5, store.Settings.Scale);
    }

    [AvaloniaFact]
    public async Task Reduced_Mode_Uses_Windows_Width_And_Small_Scales()
    {
        await using var window = new AvaloniaMainWindow();

        window.SetDisplayMode(WidgetDisplayMode.Reduced);
        Assert.Equal(WidgetDisplayMode.Reduced, window.DisplayMode);
        Assert.Equal(150, window.Width);
        Assert.Equal(236, window.Height);
        Assert.True(window.FindControl<StackPanel>("ReducedContentPanel")!.IsVisible);
        Assert.False(window.FindControl<StackPanel>("StandardContentPanel")!.IsVisible);

        window.SetWidgetScale(0.5);
        Assert.Equal(75, window.Width);
        Assert.Equal(118, window.Height);
        window.SetWidgetScale(0.75);
        Assert.Equal(112.5, window.Width);
        Assert.Equal(177, window.Height);
    }

    [Fact]
    public void Position_Is_Clamped_For_Removed_Display_And_Larger_Widget()
    {
        Assert.Equal(new PixelPoint(540, 360), AvaloniaMainWindow.ClampPosition(new(9000, 9000), new(100, 20, 1000, 780), 280, 220, 2));
        Assert.Equal(new PixelPoint(-1000, 20), AvaloniaMainWindow.ClampPosition(new(-5000, -5000), new(-1000, 20, 800, 500), 280, 220, 1));
        Assert.Equal(new PixelPoint(0, 0), AvaloniaMainWindow.ClampPosition(new(10, 10), new(0, 0, 100, 100), 280, 220, 1));
    }

    [Fact]
    public void Store_Roundtrips_Normalizes_And_Rejects_Unknown_Version_Without_Modifying_It()
    {
        string directory = Path.Combine(Path.GetTempPath(), "monitor-settings-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "settings.json");
        var store = new MacWidgetSettingsStore(path);
        try
        {
            Assert.Equal(1, store.Load().Scale);
            store.Save(new() { Scale = 0.75, DisplayMode = WidgetDisplayMode.Reduced, Topmost = true, X = -120, Y = 20 });
            Assert.Equal(new MacWidgetSettings { Scale = 0.75, DisplayMode = WidgetDisplayMode.Reduced, Topmost = true, X = -120, Y = 20 }, store.Load());
            store.Save(new() { DesktopLayer = true, ClickThrough = true, StartAtLogin = true, Topmost = true });
            Assert.Equal(new MacWidgetSettings { DesktopLayer = true, ClickThrough = true, StartAtLogin = true }, store.Load());
            store.Save(new() { Scale = 8, X = int.MaxValue, Y = 1 });
            Assert.Equal(new MacWidgetSettings(), store.Load());
            store.Save(new() { Scale = 0.1, DisplayMode = (WidgetDisplayMode)999 });
            Assert.Equal(new MacWidgetSettings(), store.Load());
            Assert.Equal(new[] { path, path + ".bak" }, Directory.GetFiles(directory).Order(StringComparer.Ordinal));
            File.WriteAllText(path, "{\"Version\":3}");
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Equal("{\"Version\":3}", File.ReadAllText(path));
            File.WriteAllText(path, "null");
            Assert.Throws<InvalidDataException>(() => store.Load());
            File.WriteAllText(path, new string(' ', 65537));
            Assert.Throws<InvalidDataException>(() => store.Load());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Store_Preserves_The_Backup_Until_Explicit_Recovery(bool corrupt)
    {
        string root = Directory.CreateTempSubdirectory("dsm-settings-").FullName;
        string path = Path.Combine(root, "mac-widget.json");
        string backup = path + ".bak";
        const string original = "{\"Version\":1,\"Scale\":0.75,\"futureOption\":true}";
        try
        {
            File.WriteAllText(path, original);
            var store = new MacWidgetSettingsStore(path);
            var legacy = store.Load();
            Assert.Equal(4, legacy.RowCount);
            Assert.Equal(1, legacy.SamplingIntervalSeconds);
            Assert.Equal("DecimalBytes", legacy.NetworkUnitSystem);
            store.Save(legacy with
            {
                Scale = 1.5,
                SamplingIntervalSeconds = 0.75,
                NetworkUnitSystem = "DecimalBits",
                ShowGpuMetrics = false,
            });
            var restored = store.Load();
            Assert.Equal(0.75, restored.SamplingIntervalSeconds);
            Assert.Equal("DecimalBits", restored.NetworkUnitSystem);
            Assert.False(restored.ShowGpuMetrics);
            Assert.Contains("futureOption", File.ReadAllText(path));
            // Version 1 builds see version 2 as a future file and leave it alone.
            Assert.Equal(MacWidgetSettings.CurrentVersion, restored.Version);
            Assert.Contains("\"Version\":2", File.ReadAllText(path));
            Assert.Equal(original, File.ReadAllText(backup));

            if (corrupt) File.WriteAllText(path, "broken settings");
            else File.Delete(path);
            var result = store.Inspect();
            Assert.Equal(MacSettingsStatus.Recoverable, result.Status);
            Assert.Throws<IOException>(() => store.Save(new()));
            Assert.Equal(original, File.ReadAllText(backup));
            if (corrupt) Assert.Equal("broken settings", File.ReadAllText(path));
            else Assert.False(File.Exists(path));

            Assert.Equal(0.75, store.Recover(result.Recovery!).Scale);
            Assert.Equal(original, File.ReadAllText(path));
            Assert.Equal(original, File.ReadAllText(backup));
            var archives = Directory.GetFiles(root, "*.corrupt-*");
            if (corrupt) Assert.Equal("broken settings", File.ReadAllText(Assert.Single(archives)));
            else Assert.Empty(archives);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Store_Rejects_Changed_Backup_And_Future_Main_And_Preserves_Main_On_Backup_Failure()
    {
        string root = Directory.CreateTempSubdirectory("dsm-settings-").FullName;
        string path = Path.Combine(root, "mac-widget.json");
        string backup = path + ".bak";
        try
        {
            var store = new MacWidgetSettingsStore(path);
            store.Save(new() { Scale = 0.75 });
            byte[] original = File.ReadAllBytes(path);
            Directory.CreateDirectory(backup);

            // Moving a file over a directory can report access denied on Windows.
            var saveError = Record.Exception(() => store.Save(new() { Scale = 1.25 }));
            Assert.True(
                saveError is IOException or UnauthorizedAccessException,
                $"Expected an I/O or access-denied error, got {saveError?.GetType().FullName ?? "no exception"}.");
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal(0.75, store.Load().Scale);
            Assert.Equal(path, Assert.Single(Directory.GetFiles(root)));

            Directory.Delete(backup);
            store.Save(new() { Scale = 1.25 });
            Assert.Equal(1.25, store.Load().Scale);
            Assert.Equal(original, File.ReadAllBytes(backup));
            File.WriteAllText(path, "broken");
            var request = store.Inspect().Recovery!;
            File.WriteAllText(backup, "{\"Version\":1,\"Scale\":1.5}");
            Assert.Throws<IOException>(() => store.Recover(request));
            Assert.Equal("broken", File.ReadAllText(path));

            const string future = "{\"Version\":99,\"Scale\":\"new format\"}";
            File.WriteAllText(path, future);
            Assert.Equal(MacSettingsStatus.FutureVersion, store.Inspect().Status);
            Assert.Throws<IOException>(() => store.Save(new()));
            Assert.Throws<IOException>(() => store.Recover(request));
            Assert.Equal(future, File.ReadAllText(path));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [AvaloniaFact]
    public async Task Settings_Window_Recovers_Only_On_Explicit_Action()
    {
        string root = Directory.CreateTempSubdirectory("dsm-settings-").FullName;
        string path = Path.Combine(root, "mac-widget.json");
        try
        {
            File.WriteAllText(path + ".bak", "{\"Version\":1,\"Scale\":0.75,\"StartAtLogin\":true}");
            var registry = new FakeStartupRegistry();
            await using var window = new AvaloniaMainWindow();
            window.EnableSettings(new MacWidgetSettingsStore(path), registry);
            window.SetWidgetScale(1.5);
            Assert.False(File.Exists(path));
            window.ShowSettings();
            Assert.True(window.SettingsWindow!.RecoverButton.IsVisible);
            window.SettingsWindow.Close();
            Assert.False(File.Exists(path));
            window.ShowSettings();
            window.SettingsWindow!.RecoverButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0.75, window.WidgetScale);
            Assert.False(window.StartAtLogin);
            Assert.Equal(0, registry.EnableCalls);
            Assert.False(window.SettingsWindow.RecoverButton.IsVisible);
            window.SettingsWindow.Close();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [AvaloniaFact]
    public async Task Startup_Toggle_Uses_Registry_And_Persists_Only_After_Success()
    {
        var store = new MemorySettingsStore();
        var registry = new FakeStartupRegistry();
        await using var window = new AvaloniaMainWindow();
        window.EnableSettings(store, registry);

        window.ToggleStartAtLogin();
        Assert.True(window.StartAtLogin);
        Assert.Equal(1, registry.EnableCalls);

        window.ToggleStartAtLogin();
        Assert.False(window.StartAtLogin);
        Assert.Equal(1, registry.DisableCalls);
    }

    [AvaloniaFact]
    public async Task Layer_Toggles_Are_Mutually_Exclusive_And_Persisted()
    {
        var store = new MemorySettingsStore();
        await using var first = new AvaloniaMainWindow();
        first.EnableSettings(store);

        first.ToggleTopmost();
        first.ToggleDesktopLayer();
        first.ToggleClickThrough();

        Assert.False(first.Topmost);
        Assert.True(first.DesktopLayer);
        Assert.True(first.ClickThrough);
        Assert.False(store.Settings.Topmost);
        Assert.True(store.Settings.DesktopLayer);
        Assert.True(store.Settings.ClickThrough);
    }

    [AvaloniaFact]
    public async Task Startup_Failure_Does_Not_Persist_The_New_State()
    {
        var store = new MemorySettingsStore();
        var registry = new FakeStartupRegistry { ThrowOnEnable = true };
        await using var window = new AvaloniaMainWindow();
        window.EnableSettings(store, registry);

        window.ToggleStartAtLogin();

        Assert.False(window.StartAtLogin);
        Assert.False(store.Settings.StartAtLogin);
        Assert.Contains("自動起動を変更できません", window.SettingsMessage);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Protected_settings_display_actual_login_registration_and_allow_first_toggle(bool registered)
    {
        string root = Directory.CreateTempSubdirectory("dsm-login-").FullName;
        try
        {
            string path = Path.Combine(root, "settings.json");
            const string future = """{"Version":99}""";
            File.WriteAllText(path, future);
            var registry = new FakeStartupRegistry { InitiallyEnabled = registered };
            await using var window = new AvaloniaMainWindow();
            window.EnableSettings(new MacWidgetSettingsStore(path), registry);
            Assert.Equal(registered, window.StartAtLogin);
            Assert.Equal(0, registry.EnableCalls + registry.DisableCalls);
            window.ToggleStartAtLogin();
            Assert.Equal(!registered, window.StartAtLogin);
            Assert.Equal(registered ? 1 : 0, registry.DisableCalls);
            Assert.Equal(future, File.ReadAllText(path));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class FakeStartupRegistry : IStartupRegistry
    {
        public int EnableCalls { get; private set; }
        public int DisableCalls { get; private set; }
        public bool ThrowOnEnable { get; init; }
        public bool InitiallyEnabled { get; init; }
        public bool IsEnabled(string executablePath) => EnableCalls + (InitiallyEnabled ? 1 : 0) > DisableCalls;
        public void Enable(string executablePath)
        {
            if (ThrowOnEnable) throw new IOException("test");
            EnableCalls++;
        }
        public void Disable() => DisableCalls++;
    }

    [AvaloniaFact]
    public async Task Invalid_Unicode_In_Unknown_Fields_Offers_Recovery_And_Does_Not_Block_Shutdown()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            const string corrupt = """{"unknown":{"values":["\uDEAD"]}}""";
            const string backup = """{"Scale":1.3}""";
            File.WriteAllText(path, corrupt);
            File.WriteAllText(path + ".bak", backup);
            var store = new MacWidgetSettingsStore(path);
            await using (var window = new AvaloniaMainWindow())
            {
                window.EnableSettings(store);
                Assert.True(window.CanRecoverSettings);
                window.SetWidgetScale(1.25);
            }
            Assert.Equal(corrupt, File.ReadAllText(path));
            Assert.Equal(backup, File.ReadAllText(path + ".bak"));
            Assert.Equal(1.3, store.Recover(store.Inspect().Recovery!).Scale);
        }
        finally { directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task Serialization_Failures_Are_Reported_And_Do_Not_Prevent_Disposal()
    {
        var store = new MemorySettingsStore { FailSerialization = true };
        await using var window = new AvaloniaMainWindow();
        window.EnableSettings(store);
        window.SetWidgetScale(1.25);
        Assert.Contains("保存できません", window.SettingsMessage);
    }

    [Theory]
    [InlineData("""{"\uD800":1}""")]
    [InlineData("""{"unknown":"\uDEAD"}""")]
    public void Malformed_Unicode_Is_Protected_Without_A_Backup(string corrupt)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(path, corrupt);
            var store = new MacWidgetSettingsStore(path);
            Assert.Equal(MacSettingsStatus.Corrupt, store.Inspect().Status);
            Assert.Throws<IOException>(() => store.Save(new()));
            Assert.Equal(corrupt, File.ReadAllText(path));
        }
        finally { directory.Delete(true); }
    }
}
