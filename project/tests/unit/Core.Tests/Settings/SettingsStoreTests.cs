using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopSystemMonitor.Core.Settings;
using Xunit;

namespace DesktopSystemMonitor.Core.Tests.Settings;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public SettingsStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dsm-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "settings.json");
    }

    [Fact]
    public void locked_primary_requires_a_fresh_load_before_saving_a_fallback()
    {
        const string future = """{"SchemaVersion":6,"future":true}""";
        const string backup = """{"SchemaVersion":5,"UiScalePercent":75}""";
        File.WriteAllText(_path, future);
        File.WriteAllText(_path + ".bak", backup);
        var store = new FileSystemSettingsStore(_path);
        AppSettings fallback;
        using (File.Open(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            fallback = store.Load();
        }

        Assert.Equal(75, fallback.UiScalePercent);
        Assert.True(store.NeedsReload);
        Assert.Throws<IOException>(() => store.Save(fallback with { UiScalePercent = 115 }));
        Assert.Equal(future, File.ReadAllText(_path));
        Assert.Equal(backup, File.ReadAllText(_path + ".bak"));
        store.Load();
        Assert.True(store.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => store.Save(fallback));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void save_detects_external_creation_or_replacement_and_recovers_on_reload(bool existed)
    {
        if (existed) File.WriteAllText(_path, """{"SchemaVersion":5}""");
        var store = new FileSystemSettingsStore(_path);
        var loaded = store.Load();
        const string external = """{"SchemaVersion":5,"UiScalePercent":125,"Extra":42}""";
        File.WriteAllText(_path, external);
        Assert.Throws<IOException>(() => store.Save(loaded));
        Assert.Equal(external, File.ReadAllText(_path));
        Assert.False(File.Exists(_path + ".bak"));
        Assert.True(store.NeedsReload);

        var fresh = store.Load();
        Assert.False(store.NeedsReload);
        Assert.Equal(125, fresh.UiScalePercent);
        store.Save(fresh with { UiScalePercent = 110 });
        Assert.Equal(110, store.Load().UiScalePercent);
        Assert.Equal(42, JsonNode.Parse(File.ReadAllText(_path))!["Extra"]!.GetValue<int>());
        Assert.Equal(external, File.ReadAllText(_path + ".bak"));
    }

    [Fact]
    public void a_change_during_flush_preserves_both_files_and_cleans_the_temporary_file()
    {
        const string future = """{"SchemaVersion":6,"source":"main"}""";
        const string backup = """{"SchemaVersion":6,"source":"backup"}""";
        File.WriteAllText(_path, """{"SchemaVersion":5}""");
        var store = new FileSystemSettingsStore(_path, stream =>
        {
            stream.Flush(flushToDisk: true);
            File.WriteAllText(_path, future);
            File.WriteAllText(_path + ".bak", backup);
        });
        var loaded = store.Load();
        Assert.Throws<IOException>(() => store.Save(loaded with { UiScalePercent = 115 }));
        Assert.Equal(future, File.ReadAllText(_path));
        Assert.Equal(backup, File.ReadAllText(_path + ".bak"));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void nonfinite_placement_values_cannot_block_unrelated_settings_changes()
    {
        File.WriteAllText(_path, """{"SchemaVersion":5,"SavedRightEdgeDip":1e999,"SavedTopEdgeDip":-1e999,"SavedMonitorDpi":1e999}""");
        var store = new FileSystemSettingsStore(_path);
        var loaded = store.Load();
        Assert.Null(loaded.SavedRightEdgeDip);
        Assert.Null(loaded.SavedTopEdgeDip);
        Assert.Null(loaded.SavedMonitorDpi);

        store.Save(loaded with { UiScalePercent = 125 });
        Assert.Equal(125, store.Load().UiScalePercent);
        store.Save(loaded with { SavedRightEdgeDip = -250, SavedTopEdgeDip = -5, SavedMonitorDpi = 0 });
        var moved = store.Load();
        Assert.Equal(-250, moved.SavedRightEdgeDip);
        Assert.Equal(-5, moved.SavedTopEdgeDip);
        Assert.Null(moved.SavedMonitorDpi);
    }

    [Fact]
    public void valid_primary_saves_preserve_a_newer_backup_even_if_added_after_load()
    {
        var store = new FileSystemSettingsStore(_path);
        store.Save(new AppSettings { UiScalePercent = 120 });
        var settings = store.Load();
        string backup = _path + ".bak";
        File.WriteAllText(backup, """{"schemaVersion":999,"SchemaVersion":5,"unknown":"keep"}""", System.Text.Encoding.UTF8);
        byte[] original = File.ReadAllBytes(backup);

        store.Save(settings with { UiScalePercent = 90 });
        store.Save(settings with { UiScalePercent = 105 });

        Assert.Equal(105, store.Load().UiScalePercent);
        Assert.Equal(original, File.ReadAllBytes(backup));
    }

    [Theory]
    [InlineData("""{"\uD800":1}""")]
    [InlineData("""{"unknown":"\uDEAD"}""")]
    [InlineData("""{"unknown":[{"\uDEAD":"value"}]}""")]
    public void malformed_unicode_falls_back_to_a_valid_backup(string corrupt)
    {
        File.WriteAllText(_path, corrupt);
        const string backup = """{"UiScalePercent":130}""";
        File.WriteAllText(_path + ".bak", backup);
        var store = new FileSystemSettingsStore(_path);
        var settings = store.Load();
        Assert.Equal(130, settings.UiScalePercent);
        store.Save(settings);
        Assert.Equal(backup, File.ReadAllText(_path + ".bak"));
    }

    [Fact]
    public void future_version_after_invalid_unicode_is_still_protected()
    {
        File.WriteAllText(_path, """{"\uD800":1,"SchemaVersion":999}""");
        var store = new FileSystemSettingsStore(_path);
        var settings = store.Load();
        Assert.True(store.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => store.Save(settings));
    }

    [Fact]
    public void backup_without_primary_restores_settings_and_preserves_unknown_fields()
    {
        File.WriteAllText(_path + ".bak", """{"UiScalePercent":145,"CustomField":"keep"}""");
        var store = new FileSystemSettingsStore(_path);
        var settings = store.Load();
        Assert.Equal(145, settings.UiScalePercent);
        store.Save(settings);
        Assert.Equal("keep", JsonNode.Parse(File.ReadAllText(_path))!["CustomField"]!.GetValue<string>());
    }

    [Fact]
    public void unreadable_primary_falls_back_to_backup_instead_of_throwing()
    {
        // Opening a directory as the primary file is denied like an ACL-protected file.
        Directory.CreateDirectory(_path);
        File.WriteAllText(_path + ".bak", """{"UiScalePercent":145}""");
        var store = new FileSystemSettingsStore(_path);

        AppSettings settings = store.Load();

        Assert.Equal(145, settings.UiScalePercent);
        Assert.False(store.IsReadOnly);
    }

    [Fact]
    public void future_backup_without_primary_is_read_only()
    {
        File.WriteAllText(_path + ".bak", """{"SchemaVersion":999}""");
        var store = new FileSystemSettingsStore(_path);
        var settings = store.Load();
        Assert.True(store.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => store.Save(settings));
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void missing_file_returns_defaults()
    {
        var store = new FileSystemSettingsStore(_path);
        var settings = store.Load();
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(1.0, settings.SamplingIntervalSeconds);
        Assert.True(settings.ClickThrough);
        Assert.Equal(WidgetDisplayMode.Standard, settings.DisplayMode);
        Assert.Equal(WindowLayerMode.AlwaysOnTop, settings.LayerMode);
        Assert.Equal("#FF5DCAA5", settings.RxAccentColor);
        Assert.Equal("#FFEF9F27", settings.TxAccentColor);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(60)]
    [InlineData(62.5)]
    [InlineData(74)]
    [InlineData(75)]
    [InlineData(85)]
    [InlineData(100)]
    [InlineData(200)]
    public void ui_scale_down_to_50_percent_round_trips_through_store(double scalePercent)
    {
        var store = new FileSystemSettingsStore(_path);
        store.Save(new AppSettings { UiScalePercent = scalePercent }.Normalized());

        Assert.Equal(scalePercent, new FileSystemSettingsStore(_path).Load().UiScalePercent);
        Assert.Equal(
            scalePercent,
            JsonNode.Parse(File.ReadAllText(_path))!["UiScalePercent"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("""{"SchemaVersion":5,"UiScalePercent":49}""", 50)]
    [InlineData("""{"SchemaVersion":5,"UiScalePercent":201}""", 200)]
    [InlineData("""{"SchemaVersion":5,"UiScalePercent":60}""", 60)]
    [InlineData("""{"SchemaVersion":5}""", 100)]
    public void ui_scale_read_from_file_is_clamped_instead_of_rejected(string json, double expected)
    {
        File.WriteAllText(_path, json);

        Assert.Equal(expected, new FileSystemSettingsStore(_path).Load().UiScalePercent);
    }

    [Fact]
    public void save_then_load_round_trips_customized_values()
    {
        var store = new FileSystemSettingsStore(_path);
        var original = new AppSettings
        {
            SamplingIntervalSeconds = 2.0,
            UiScalePercent = 125,
            DisplayMode = WidgetDisplayMode.Reduced,
            LayerMode = WindowLayerMode.AlwaysOnTop,
            NetworkUnitSystem = DesktopSystemMonitor.Core.Formatting.RateUnitSystem.FixedKilobitsPerSecond,
            ClickThrough = false,
            StartWithWindows = true,
            RxAccentColor = "#FF112233",
            TxAccentColor = "#FF445566",
            BatteryChargeTargetPercent = 90,
            LearnedBatteryChargeTargetPercent = 80,
            BatteryChargeTargetCandidatePercent = 60,
            BackgroundEnabled = true,
            BackgroundOpacity = 0.42,
            BackgroundFillMode = BackgroundFillMode.EdgeFade,
            BackgroundEdgeFadePercent = 35,
            HideBackgroundBehindWindows = true,
            BackgroundColor = "#FF123456",
        }.Normalized();
        store.Save(original);

        var loaded = store.Load();
        Assert.Equal(original.SamplingIntervalSeconds, loaded.SamplingIntervalSeconds);
        Assert.Equal(original.UiScalePercent, loaded.UiScalePercent);
        Assert.Equal(WidgetDisplayMode.Reduced, loaded.DisplayMode);
        Assert.Equal(original.LayerMode, loaded.LayerMode);
        Assert.Equal(original.NetworkUnitSystem, loaded.NetworkUnitSystem);
        Assert.False(loaded.ClickThrough);
        Assert.True(loaded.StartWithWindows);
        Assert.Equal(original.RxAccentColor, loaded.RxAccentColor);
        Assert.Equal(original.TxAccentColor, loaded.TxAccentColor);
        Assert.Equal(90, loaded.BatteryChargeTargetPercent);
        Assert.Equal(80, loaded.LearnedBatteryChargeTargetPercent);
        Assert.Equal(60, loaded.BatteryChargeTargetCandidatePercent);
        Assert.True(loaded.BackgroundEnabled);
        Assert.Equal(0.42, loaded.BackgroundOpacity);
        Assert.Equal(BackgroundFillMode.EdgeFade, loaded.BackgroundFillMode);
        Assert.Equal(35, loaded.BackgroundEdgeFadePercent);
        Assert.True(loaded.HideBackgroundBehindWindows);
        Assert.Equal("#FF123456", loaded.BackgroundColor);
    }

    [Fact]
    public void legacy_argb_background_supplies_opacity_only_when_new_field_is_absent()
    {
        File.WriteAllText(_path, """{ "SchemaVersion": 1, "BackgroundColor": "#80112233" }""");
        var store = new FileSystemSettingsStore(_path);

        AppSettings loaded = store.Load();

        Assert.False(loaded.BackgroundEnabled);
        Assert.Null(loaded.BackgroundOpacity);
        Assert.Equal(BackgroundFillMode.Solid, loaded.BackgroundFillMode);
        Assert.Equal(22, loaded.BackgroundEdgeFadePercent);
        Assert.Equal("#112233", loaded.EffectiveBackgroundRgb);
        Assert.Equal(128d / 255d, loaded.EffectiveBackgroundOpacity, 10);
    }

    [Fact]
    public void schema_three_primary_and_backup_migrate_to_schema_four()
    {
        File.WriteAllText(_path, "{ \"SchemaVersion\": 3, \"DisplayMode\": \"Reduced\" }");
        var primaryStore = new FileSystemSettingsStore(_path);
        AppSettings primary = primaryStore.Load();

        Assert.False(primaryStore.IsReadOnly);
        Assert.Equal(WidgetDisplayMode.Reduced, primary.DisplayMode);
        Assert.Equal(AppSettings.CurrentSchemaVersion, primary.SchemaVersion);

        File.WriteAllText(_path, "{broken");
        File.WriteAllText(_path + ".bak", "{ \"SchemaVersion\": 3, \"FutureOption\": true }");
        var backupStore = new FileSystemSettingsStore(_path);
        AppSettings backup = backupStore.Load();

        Assert.False(backupStore.IsReadOnly);
        Assert.Equal(WidgetDisplayMode.Standard, backup.DisplayMode);
        Assert.Equal(AppSettings.CurrentSchemaVersion, backup.SchemaVersion);
    }

    [Fact]
    public void save_uses_atomic_replace_and_leaves_a_backup()
    {
        var store = new FileSystemSettingsStore(_path);
        store.Save(new AppSettings());
        store.Save(new AppSettings { SamplingIntervalSeconds = 3.0 });
        Assert.True(File.Exists(_path));
        Assert.True(File.Exists(_path + ".bak"));
    }

    [Fact]
    public void flush_failure_does_not_replace_the_primary_file()
    {
        const string original = """{ "SchemaVersion": 1, "Opacity": 0.75 }""";
        File.WriteAllText(_path, original);
        var store = new FileSystemSettingsStore(
            _path,
            _ => throw new IOException("injected flush failure"));

        Assert.Throws<IOException>(() => store.Save(new AppSettings { Opacity = 0.5 }));

        Assert.Equal(original, File.ReadAllText(_path));
        Assert.False(File.Exists(_path + ".bak"));
    }

    [Fact]
    public void corrupted_file_falls_back_to_defaults_without_throwing()
    {
        File.WriteAllText(_path, "{not json");
        var store = new FileSystemSettingsStore(_path);
        var loaded = store.Load();
        Assert.Equal(1.0, loaded.SamplingIntervalSeconds);
    }

    [Fact]
    public void sampling_interval_is_clamped_to_valid_range()
    {
        var store = new FileSystemSettingsStore(_path);
        store.Save(new AppSettings { SamplingIntervalSeconds = 0.1 });
        Assert.Equal(0.5, store.Load().SamplingIntervalSeconds);
        store.Save(new AppSettings { SamplingIntervalSeconds = 10 });
        Assert.Equal(5.0, store.Load().SamplingIntervalSeconds);
    }

    [Fact]
    public void unknown_numeric_enum_values_fall_back_to_defaults()
    {
        File.WriteAllText(
            _path,
            """{ "SchemaVersion": 1, "LayerMode": 999, "NetworkUnitSystem": 999 }""");
        var store = new FileSystemSettingsStore(_path);

        AppSettings loaded = store.Load();

        Assert.Equal(WindowLayerMode.AlwaysOnTop, loaded.LayerMode);
        Assert.Equal(DesktopSystemMonitor.Core.Formatting.RateUnitSystem.DecimalBytes, loaded.NetworkUnitSystem);
    }

    [Fact]
    public void save_preserves_unknown_fields_loaded_from_disk()
    {
        File.WriteAllText(_path, """{ "SchemaVersion": 1, "FutureOption": { "Enabled": true } }""");
        var store = new FileSystemSettingsStore(_path);
        AppSettings loaded = store.Load();
        store.Save(loaded with { Opacity = 0.75 });

        string json = File.ReadAllText(_path);
        Assert.Contains("FutureOption", json, StringComparison.Ordinal);
        Assert.Contains("Enabled", json, StringComparison.Ordinal);
    }

    [Fact]
    public void temperature_overrides_round_trip_false_and_explicit_null()
    {
        var store = new FileSystemSettingsStore(_path);
        store.Save(new AppSettings
        {
            ShowTemperatures = true,
            ShowCpuTemperature = false,
            ShowGpuTemperature = null,
        });

        AppSettings loaded = store.Load();
        string json = File.ReadAllText(_path);

        Assert.False(loaded.EffectiveShowCpuTemperature);
        Assert.True(loaded.EffectiveShowGpuTemperature);
        Assert.Contains("\"ShowCpuTemperature\": false", json, StringComparison.Ordinal);
        Assert.Contains("\"ShowGpuTemperature\": null", json, StringComparison.Ordinal);
    }

    [Fact]
    public void legacy_temperature_only_json_is_inherited_by_both_overrides()
    {
        File.WriteAllText(_path, """{ "SchemaVersion": 1, "ShowTemperatures": true, "FutureOption": 7 }""");
        var store = new FileSystemSettingsStore(_path);

        AppSettings loaded = store.Load();
        store.Save(loaded with { ShowCpuTemperature = true, ShowGpuTemperature = false });
        string json = File.ReadAllText(_path);

        Assert.True(loaded.EffectiveShowCpuTemperature);
        Assert.True(loaded.EffectiveShowGpuTemperature);
        Assert.Contains("FutureOption", json, StringComparison.Ordinal);
        Assert.Contains("\"ShowGpuTemperature\": false", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("red", "#FFF3F3F3")]
    [InlineData("#abcdef", "#ABCDEF")]
    [InlineData("#80aabbcc", "#80AABBCC")]
    public void color_settings_are_normalized(string input, string expected)
    {
        Assert.Equal(expected, new AppSettings { ForegroundColor = input }.Normalized().ForegroundColor);
    }

    [Fact]
    public void arrow_colors_use_independent_fallbacks()
    {
        AppSettings settings = new AppSettings
        {
            RxAccentColor = "invalid",
            TxAccentColor = "#80abcdef",
        }.Normalized();

        Assert.Equal("#FF5DCAA5", settings.RxAccentColor);
        Assert.Equal("#80ABCDEF", settings.TxAccentColor);
    }

    [Fact]
    public void future_schema_is_never_overwritten_by_this_version()
    {
        const string futureJson = """{ "SchemaVersion": 42, "FutureOption": "keep-me" }""";
        File.WriteAllText(_path, futureJson);
        var store = new FileSystemSettingsStore(_path);

        AppSettings defaults = store.Load();
        Assert.True(store.IsReadOnly);
        Assert.Equal(AppSettings.CurrentSchemaVersion, defaults.SchemaVersion);
        Assert.Throws<InvalidOperationException>(() => store.Save(defaults with { Opacity = 0.5 }));
        Assert.Equal(futureJson, File.ReadAllText(_path));
    }

    [Fact]
    public void future_schema_with_unknown_enum_is_read_only_not_corrupt()
    {
        const string futureJson =
            """{ "SchemaVersion": 42, "LayerMode": "FutureDesktopLayer", "FutureOption": "keep-me" }""";
        File.WriteAllText(_path, futureJson);
        var store = new FileSystemSettingsStore(_path);

        _ = store.Load();

        Assert.True(store.IsReadOnly);
        Assert.Equal(futureJson, File.ReadAllText(_path));
    }

    [Fact]
    public void future_schema_backup_also_makes_store_read_only()
    {
        File.WriteAllText(_path, "{broken");
        File.WriteAllText(_path + ".bak", """{ "SchemaVersion": 42, "FutureOption": true }""");
        var store = new FileSystemSettingsStore(_path);

        AppSettings defaults = store.Load();
        Assert.Throws<InvalidOperationException>(() => store.Save(defaults));
        Assert.Equal("{broken", File.ReadAllText(_path));
    }

    [Fact]
    public void pre_feature_writer_preserves_unknown_battery_learning_fields()
    {
        const string original =
            """{ "SchemaVersion": 1, "Opacity": 1.0, "BatteryChargeTargetPercent": 90, "LearnedBatteryChargeTargetPercent": 80, "BatteryChargeTargetCandidatePercent": 60 }""";
        JsonObject preservedRoot = JsonNode.Parse(original)!.AsObject();
        PreFeatureSettings loaded = preservedRoot.Deserialize<PreFeatureSettings>()!;
        JsonObject fieldsKnownToOldVersion = JsonSerializer.SerializeToNode(
            loaded with { Opacity = 0.75 })!.AsObject();
        foreach ((string key, JsonNode? value) in fieldsKnownToOldVersion)
        {
            preservedRoot[key] = value?.DeepClone();
        }
        string json = preservedRoot.ToJsonString();

        JsonObject saved = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(90, saved["BatteryChargeTargetPercent"]!.GetValue<int>());
        Assert.Equal(80, saved["LearnedBatteryChargeTargetPercent"]!.GetValue<int>());
        Assert.Equal(60, saved["BatteryChargeTargetCandidatePercent"]!.GetValue<int>());
        Assert.Equal(0.75, saved["Opacity"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("""{"schemaVersion":"6"}""")]
    [InlineData("""{"SchemaVersion":6.5}""")]
    [InlineData("""{"schemaVersion":-1}""")]
    [InlineData("""{"UiScalePercent":90,"UiScalePercent":120}""")]
    public void damaged_main_preserves_backup_through_failed_save_and_retry(string damaged)
    {
        const string backup = """{"UiScalePercent":140}""";
        File.WriteAllText(_path, damaged);
        File.WriteAllText(_path + ".bak", backup);
        bool fail = true;
        var store = new FileSystemSettingsStore(_path, stream =>
        {
            if (fail) throw new IOException("flush");
            stream.Flush(true);
        });
        var recovered = store.Load();
        Assert.Equal(140, recovered.UiScalePercent);
        Assert.Throws<IOException>(() => store.Save(recovered));
        fail = false;
        store.Save(recovered with { UiScalePercent = 125 });
        Assert.Equal(backup, File.ReadAllText(_path + ".bak"));
        var firstSave = File.ReadAllText(_path);
        Assert.Equal(125, store.Load().UiScalePercent);
        store.Save(recovered);
        Assert.Equal(firstSave, File.ReadAllText(_path + ".bak"));
    }

    [Theory]
    [InlineData("""{"schemaVersion":6}""")]
    [InlineData("""{"schemaVersion":6,"SchemaVersion":5}""")]
    [InlineData("""{"SchemaVersion":5,"SchemaVersion":6,"UiScalePercent":90,"UiScalePercent":120}""")]
    public void any_future_declaration_protects_both_files(string future)
    {
        File.WriteAllText(_path, future);
        File.WriteAllText(_path + ".bak", "{}");
        var store = new FileSystemSettingsStore(_path);
        var settings = store.Load();
        Assert.True(store.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => store.Save(settings));
        Assert.Equal(future, File.ReadAllText(_path));
        Assert.Equal("{}", File.ReadAllText(_path + ".bak"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void aliases_round_trip_with_one_canonical_key_and_case_sensitive_extensions(int version)
    {
        File.WriteAllText(_path, $$"""{"schemaVersion":{{version}},"uiScalePercent":140,"custom":1,"Custom":2}""");
        var store = new FileSystemSettingsStore(_path);
        var settings = store.Load();
        Assert.Equal(140, settings.UiScalePercent);
        store.Save(settings);
        using var saved = JsonDocument.Parse(File.ReadAllBytes(_path));
        var keys = saved.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Single(keys, k => k.Equals("SchemaVersion", StringComparison.OrdinalIgnoreCase));
        Assert.Single(keys, k => k.Equals("UiScalePercent", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(140, saved.RootElement.GetProperty("UiScalePercent").GetDouble());
        Assert.Equal(1, saved.RootElement.GetProperty("custom").GetInt32());
        Assert.Equal(2, saved.RootElement.GetProperty("Custom").GetInt32());
    }

    [Fact]
    public void duplicate_properties_in_both_files_return_defaults()
    {
        const string invalid = """{"UiScalePercent":140,"UiScalePercent":120}""";
        File.WriteAllText(_path, invalid);
        File.WriteAllText(_path + ".bak", invalid);
        Assert.Equal(100, new FileSystemSettingsStore(_path).Load().UiScalePercent);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    private sealed record PreFeatureSettings
    {
        public int SchemaVersion { get; init; }
        public double Opacity { get; init; }
    }
}
