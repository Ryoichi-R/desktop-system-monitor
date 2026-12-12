using DesktopSystemMonitor.Core.Formatting;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopSystemMonitor.Core.Settings;

namespace DesktopSystemMonitor.App;

internal sealed record MacWidgetSettings
{
    public string NetworkUnitSystem { get; init; } = nameof(RateUnitSystem.DecimalBytes);
    public double SamplingIntervalSeconds { get; init; } = 1;
    public bool ShowCpuMetrics { get; init; } = true;
    public bool ShowMemoryMetrics { get; init; } = true;
    public bool ShowGpuMetrics { get; init; } = true;
    public bool ShowNetworkMetrics { get; init; } = true;

    internal RateUnitSystem Unit =>
        string.Equals(NetworkUnitSystem, nameof(RateUnitSystem.DecimalBits), StringComparison.OrdinalIgnoreCase)
            ? RateUnitSystem.DecimalBits
            : string.Equals(NetworkUnitSystem, nameof(RateUnitSystem.FixedKilobitsPerSecond), StringComparison.OrdinalIgnoreCase)
                ? RateUnitSystem.FixedKilobitsPerSecond
                : RateUnitSystem.DecimalBytes;

    internal int RowCount => (ShowCpuMetrics ? 1 : 0) + (ShowMemoryMetrics ? 1 : 0)
        + (ShowGpuMetrics ? 1 : 0) + (ShowNetworkMetrics ? 1 : 0);

    public int CpuPeakWindowSeconds { get; init; } = 60;
    public int NetworkPeakWindowSeconds { get; init; } = 60;
    // Version 2 adds the unit, interval and row fields. Older builds treat it
    // as a future version, so they keep the file instead of dropping the fields.
    internal const int CurrentVersion = 2;
    internal const int MinimumReadableVersion = 1;
    public int Version { get; init; } = CurrentVersion;
    public double Scale { get; init; } = 1;
    public WidgetDisplayMode DisplayMode { get; init; } = WidgetDisplayMode.Standard;
    public bool DiagnosticLogging { get; init; }
    public bool HideWhenFullScreen { get; init; } = true;
    public bool Topmost { get; init; }
    public bool DesktopLayer { get; init; }
    public bool ClickThrough { get; init; }
    public bool StartAtLogin { get; init; }
    public int? X { get; init; }
    public int? Y { get; init; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; init; }

    internal MacWidgetSettings Normalize() => this with
    {
        Version = CurrentVersion,
        NetworkUnitSystem = Unit.ToString(),
        SamplingIntervalSeconds = double.IsFinite(SamplingIntervalSeconds) ? Math.Clamp(SamplingIntervalSeconds, 0.5, 5) : 1,
        ShowCpuMetrics = ShowCpuMetrics || RowCount == 0,
        ShowMemoryMetrics = ShowMemoryMetrics || RowCount == 0,
        ShowGpuMetrics = ShowGpuMetrics || RowCount == 0,
        ShowNetworkMetrics = ShowNetworkMetrics || RowCount == 0,
        CpuPeakWindowSeconds = Math.Clamp(CpuPeakWindowSeconds, 10, 60),
        NetworkPeakWindowSeconds = Math.Clamp(NetworkPeakWindowSeconds, 10, 60),
        Scale = double.IsFinite(Scale) && Scale is >= 0.5 and <= 1.5 ? Math.Round(Scale * 100, MidpointRounding.AwayFromZero) / 100 : 1,
        DisplayMode = Enum.IsDefined(DisplayMode) ? DisplayMode : WidgetDisplayMode.Standard,
        Topmost = DesktopLayer ? false : Topmost,
        X = X is >= -100000 and <= 100000 && Y is >= -100000 and <= 100000 ? X : null,
        Y = X is >= -100000 and <= 100000 && Y is >= -100000 and <= 100000 ? Y : null,
    };
}

internal interface IMacWidgetSettingsStore
{
    MacWidgetSettings Load();
    void Save(MacWidgetSettings settings);
}

internal enum MacSettingsStatus { Normal, Missing, Corrupt, Inaccessible, FutureVersion, TooLarge, Recoverable }

internal sealed record MacSettingsRecovery(string? MainHash, string BackupHash);
internal sealed record MacSettingsRead(MacSettingsStatus Status, MacWidgetSettings? Settings = null, MacSettingsRecovery? Recovery = null);

internal sealed class MacSettingsChangedException() : IOException("Settings changed after loading.");
internal sealed class MacSettingsSizeException() : IOException("The encoded settings exceed 64 KiB.");

internal sealed class MacWidgetSettingsStore(string path) : IMacWidgetSettingsStore
{
    private const int MaximumSize = 65536;
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        // Preserve ordinary UTF-8 text in extension fields without expanding it to \uXXXX.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };
    private bool _observed;
    private string? _primaryHash;
    private byte[]? _unchangedBytes;
    private string BackupPath => path + ".bak";

    internal static MacWidgetSettingsStore CreateDefault() => new(new DesktopSystemMonitor.Mac.MacAppPathProvider().SettingsFilePath);

    public MacWidgetSettings Load() => Inspect() switch
    {
        { Status: MacSettingsStatus.Normal, Settings: { } settings } => settings,
        { Status: MacSettingsStatus.Missing } => new(),
        _ => throw new InvalidDataException("Settings are protected from automatic replacement."),
    };

    internal MacSettingsRead Inspect()
    {
        try
        {
            var main = Read(path);
            if (main.Status is MacSettingsStatus.Missing or MacSettingsStatus.Corrupt)
            {
                var backup = Read(BackupPath);
                if (backup.Status is MacSettingsStatus.FutureVersion or MacSettingsStatus.TooLarge)
                    return new(backup.Status);
                if (backup is { Status: MacSettingsStatus.Normal, Hash: { } hash })
                    return new(MacSettingsStatus.Recoverable, Recovery: new(main.Hash, hash));
            }
            if (main.Status == MacSettingsStatus.Normal)
                return new(main.Status, Remember(main.Settings!, main.Hash));
            if (main.Status == MacSettingsStatus.Missing) Remember(null, null);
            return new(main.Status);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(MacSettingsStatus.Inaccessible);
        }
    }

    private MacWidgetSettings? Remember(MacWidgetSettings? settings, string? hash)
    {
        _observed = true;
        _primaryHash = hash;
        var normalized = settings?.Normalize();
        // A legacy file still needs to be upgraded even without a user edit.
        _unchangedBytes = settings?.Version == MacWidgetSettings.CurrentVersion
            ? JsonSerializer.SerializeToUtf8Bytes(normalized, Options) : null;
        return normalized;
    }

    public void Save(MacWidgetSettings settings)
    {
        if (settings.Version is < MacWidgetSettings.MinimumReadableVersion or > MacWidgetSettings.CurrentVersion)
            throw new InvalidDataException("Cannot save an unsupported settings version.");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(settings.Normalize(), Options);
        if (bytes.Length > MaximumSize) throw new MacSettingsSizeException();
        if (_unchangedBytes is not null && _unchangedBytes.AsSpan().SequenceEqual(bytes)) return;

        var main = Read(path);
        var backup = Read(BackupPath);
        if (main.Status == MacSettingsStatus.TooLarge ||
            (main.Status == MacSettingsStatus.Missing && backup.Status == MacSettingsStatus.TooLarge))
            throw new MacSettingsSizeException();
        if (main.Status != MacSettingsStatus.Normal &&
            (main.Status != MacSettingsStatus.Missing || backup.Status is MacSettingsStatus.Normal or MacSettingsStatus.FutureVersion))
            throw new IOException("Settings must be recovered before saving.");
        if (_observed && main.Hash != _primaryHash) throw new MacSettingsChangedException();

        if (main.Bytes is { } old && old.AsSpan().SequenceEqual(bytes))
        {
            _observed = true;
            _primaryHash = main.Hash;
            _unchangedBytes = bytes;
            return;
        }

        string temporary = Stage(bytes);
        try
        {
            if (main.Bytes is { } validMain && backup.Status is MacSettingsStatus.Normal or MacSettingsStatus.Missing)
                ReplaceBackup(validMain, main.Hash, backup.Hash);
            else if (main.Status == MacSettingsStatus.Missing)
                RequireHash(BackupPath, backup.Hash);
            RequireHash(path, main.Hash);
            File.Move(temporary, path, overwrite: true);
            _observed = true;
            _primaryHash = Convert.ToHexString(SHA256.HashData(bytes));
            _unchangedBytes = bytes;
        }
        finally { File.Delete(temporary); }
    }

    internal MacWidgetSettings Recover(MacSettingsRecovery request)
    {
        var main = Read(path);
        var backup = Read(BackupPath);
        if (main.Status is not (MacSettingsStatus.Missing or MacSettingsStatus.Corrupt) ||
            main.Hash != request.MainHash || backup.Hash != request.BackupHash ||
            backup is not { Status: MacSettingsStatus.Normal, Bytes: { } bytes, Settings: { } settings })
            throw new IOException("Settings or backup changed after recovery was offered.");

        string temporary = Stage(bytes);
        try
        {
            if (main.Hash is { } originalHash)
            {
                string archive = path + $".corrupt-{Guid.NewGuid():N}";
                File.Copy(path, archive, overwrite: false);
                RequireHash(archive, originalHash);
            }
            RequireHash(path, main.Hash);
            RequireHash(BackupPath, backup.Hash);
            File.Move(temporary, path, overwrite: true);
            return Remember(settings, backup.Hash)!;
        }
        finally { File.Delete(temporary); }
    }

    private static string? HashFile(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > MaximumSize) throw new MacSettingsChangedException();
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void RequireHash(string file, string? expected)
    {
        if (HashFile(file) != expected) throw new MacSettingsChangedException();
    }

    private string Stage(byte[] bytes)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".mac-widget-{Guid.NewGuid():N}.tmp");
        try
        {
            using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return temporary;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private void ReplaceBackup(byte[] bytes, string? mainHash, string? backupHash)
    {
        string temporary = Stage(bytes);
        try
        {
            RequireHash(path, mainHash);
            RequireHash(BackupPath, backupHash);
            File.Move(temporary, BackupPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static (MacSettingsStatus Status, string? Hash, byte[]? Bytes, MacWidgetSettings? Settings) Read(string file)
    {
        FileStream stream;
        try { stream = File.OpenRead(file); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return (MacSettingsStatus.Missing, null, null, null); }

        using (stream)
        {
            if (stream.Length > MaximumSize)
                return (MacSettingsStatus.TooLarge, null, null, null);
            byte[] bytes = new byte[MaximumSize + 1];
            int count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count > MaximumSize)
                return (MacSettingsStatus.TooLarge, null, null, null);
            Array.Resize(ref bytes, count);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            try
            {
                ReadOnlySpan<byte> json = bytes;
                if (json.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf])) json = json[3..];
                // Inspect the version before deserializing fields which may change in future versions.
                using var document = JsonDocument.Parse(json.ToArray());
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (property.NameEquals(nameof(MacWidgetSettings.Version)) &&
                            property.Value.ValueKind == JsonValueKind.Number &&
                            property.Value.GetDouble() > MacWidgetSettings.CurrentVersion)
                            return (MacSettingsStatus.FutureVersion, hash, null, null);
                    }
                }
                SettingsMigrator.ValidateJson(json, checkSchemaVersion: false);
                var settings = JsonSerializer.Deserialize<MacWidgetSettings>(json, Options);
                if (settings?.Version is >= MacWidgetSettings.MinimumReadableVersion and <= MacWidgetSettings.CurrentVersion)
                {
                    if (JsonSerializer.SerializeToUtf8Bytes(settings.Normalize(), Options).Length > MaximumSize)
                        return (MacSettingsStatus.TooLarge, hash, null, null);
                    return (MacSettingsStatus.Normal, hash, bytes, settings);
                }
            }
            catch (JsonException) { }
            return (MacSettingsStatus.Corrupt, hash, null, null);
        }
    }
}
