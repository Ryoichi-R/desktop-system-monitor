using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;

namespace DesktopSystemMonitor.Core.Settings;

/// <summary>
/// Persists <see cref="AppSettings"/> to a JSON file using write-to-temp +
/// File.Replace for atomicity, with a .bak fallback if the primary is
/// corrupted at read time.
/// </summary>
public sealed class FileSystemSettingsStore : ISettingsStore
{
    private readonly string _path;
    private readonly string _backupPath;
    private readonly object _gate = new();
    private readonly Action<FileStream> _flushToDisk;
    private JsonObject? _preservedRoot;
    private bool _readOnlyDueToFutureSchema;

    private enum PrimaryState { Unchecked, Observed, NeedsReload }
    private PrimaryState _primaryState;
    private string? _primaryHash;
    private bool _loadedFromBackup;

    internal bool NeedsReload
    {
        get { lock (_gate) return _primaryState == PrimaryState.NeedsReload; }
    }

    public bool IsReadOnly
    {
        get
        {
            lock (_gate)
            {
                return _readOnlyDueToFutureSchema;
            }
        }
    }

    public FileSystemSettingsStore(string path)
        : this(path, stream => stream.Flush(flushToDisk: true))
    {
    }

    internal FileSystemSettingsStore(string path, Action<FileStream> flushToDisk)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _flushToDisk = flushToDisk ?? throw new ArgumentNullException(nameof(flushToDisk));
        _backupPath = path + ".bak";
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            _readOnlyDueToFutureSchema = false;
            _loadedFromBackup = false;
            _preservedRoot = null;
            _primaryState = PrimaryState.NeedsReload;
            try
            {
                byte[]? primary = ReadPrimary();
                _primaryHash = Hash(primary);
                _primaryState = PrimaryState.Observed;
                if (primary is not null) return LoadFrom(primary);
            }
            catch (UnsupportedSettingsVersionException)
            {
                _readOnlyDueToFutureSchema = true;
                return new AppSettings().Normalized();
            }
            catch (Exception ex) when (IsRecoverableReadFailure(ex))
            {
                // A readable but malformed file has a known hash. An inaccessible
                // file must be loaded again before the fallback can be saved.
            }

            if (File.Exists(_backupPath))
            {
                try
                {
                    var restored = LoadFrom(File.ReadAllBytes(_backupPath));
                    _loadedFromBackup = true;
                    return restored;
                }
                catch (UnsupportedSettingsVersionException)
                {
                    _readOnlyDueToFutureSchema = true;
                }
                catch (Exception ex) when (IsRecoverableReadFailure(ex)) { }
            }
            return new AppSettings().Normalized();
        }
    }

    private byte[]? ReadPrimary()
    {
        try { return File.ReadAllBytes(_path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static string? Hash(byte[]? bytes) =>
        bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));

    private void RequireUnchangedPrimary()
    {
        if (_primaryState == PrimaryState.Observed && Hash(ReadPrimary()) == _primaryHash) return;
        _primaryState = PrimaryState.NeedsReload;
        throw new IOException("Settings changed or could not be read. Reload before saving.");
    }

    private static bool IsRecoverableReadFailure(Exception ex) =>
        ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException;

    private static ReadOnlySpan<byte> CheckedJson(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[Encoding.UTF8.Preamble.Length..];
        SettingsMigrator.ValidateJson(json, checkSchemaVersion: true);
        return json;
    }

    private bool CanReplaceBackup()
    {
        if (_loadedFromBackup) return false;
        try
        {
            CheckedJson(File.ReadAllBytes(_backupPath));
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (JsonException) { return true; }
        catch (Exception ex) when (ex is UnsupportedSettingsVersionException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private AppSettings LoadFrom(byte[] bytes)
    {
        ReadOnlySpan<byte> json = CheckedJson(bytes);
        JsonNode? node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (node is null)
        {
            throw new InvalidDataException("Settings JSON was null.");
        }
        JsonNode migrated = SettingsMigrator.Migrate(node);
        AppSettings? loaded = migrated.Deserialize<AppSettings>(SettingsMigrator.SerializerOptions)
            ?? throw new InvalidDataException("Settings JSON did not deserialize.");
        _preservedRoot = migrated.DeepClone().AsObject();
        return loaded.Normalized();
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            if (_primaryState == PrimaryState.Unchecked) Load();
            if (_readOnlyDueToFutureSchema)
            {
                throw new InvalidOperationException("Settings are read-only because the file was written by a newer application version.");
            }
            RequireUnchangedPrimary();
            AppSettings normalized = settings.Normalized();

            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            JsonObject current = JsonSerializer.SerializeToNode(normalized, SettingsMigrator.SerializerOptions)!.AsObject();
            JsonObject merged = _preservedRoot?.DeepClone().AsObject() ?? new JsonObject();
            foreach ((string key, JsonNode? value) in current)
            {
                merged[key] = value?.DeepClone();
            }
            string json = merged.ToJsonString(SettingsMigrator.SerializerOptions);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            string temporary = _path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    _flushToDisk(stream);
                }

                string? backup = _primaryHash is not null && CanReplaceBackup() ? _backupPath : null;
                RequireUnchangedPrimary();
                if (_primaryHash is not null)
                    File.Replace(temporary, _path, backup);
                else
                    File.Move(temporary, _path);
                _primaryHash = Hash(bytes);
                _loadedFromBackup = false;
                _preservedRoot = merged;
            }
            finally { File.Delete(temporary); }
        }
    }
}
