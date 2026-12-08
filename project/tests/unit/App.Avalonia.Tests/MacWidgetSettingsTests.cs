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
    internal bool FailLoad, FailSave;
    internal int Saves;
    public MacWidgetSettings Load() => FailLoad ? throw new InvalidDataException("test") : Settings;
    public void Save(MacWidgetSettings settings)
    {
        if (FailSave) throw new IOException("test");
        Settings = settings;
        Saves++;
    }
}

public sealed class MacWidgetSettingsTests
{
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
            const string future = """{"Version":2,"NewUserSetting":"keep"}""";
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

    [Fact]
    public void saving_a_valid_primary_preserves_a_future_backup()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            var store = new MacWidgetSettingsStore(path);
            store.Save(new() { Scale = 0.75 });
            const string future = """{"Version":2,"NewUserSetting":"keep"}""";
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
            File.WriteAllText(path, "{\"Version\":2}");
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Equal("{\"Version\":2}", File.ReadAllText(path));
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
            store.Save(store.Load() with { Scale = 1.5 });
            Assert.Contains("futureOption", File.ReadAllText(path));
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
}
