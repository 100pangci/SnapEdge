using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SnapEdge.Core;

namespace SnapEdge.App.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new ClampedByteConverter() },
    };
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private long _revision;
    private long _savedRevision;

    public SettingsService(string? configPath = null)
    {
        var appData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(appData) || !Path.IsPathFullyQualified(appData))
            appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        ConfigPath = configPath ?? Path.Combine(appData, "SnapEdge", "settings.json");
    }

    public string ConfigPath { get; }
    public string? Warning { get; private set; }
    public bool IsReadOnly => Warning != null;

    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            Warning = null;
            var settings = new AppSettings();
            try
            {
                byte[] source;
                try { source = await File.ReadAllBytesAsync(ConfigPath, cancellationToken); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    return settings;
                }

                var offset = source.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
                using var document = JsonDocument.Parse(source.AsMemory(offset));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new JsonException();
                var version = 1; // v1.0.1 was unversioned.
                foreach (var field in root.EnumerateObject())
                {
                    if (!field.Name.Equals("Version", StringComparison.OrdinalIgnoreCase) &&
                        !field.Name.Equals("SchemaVersion", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetInt32(out version) ||
                        version is < 1 or > AppSettings.CurrentVersion)
                    {
                        Warning = "设置版本不受支持。本次使用默认值，不覆盖原文件。";
                        return settings;
                    }
                }

                settings = root.Deserialize<AppSettings>(JsonOptions) ?? throw new JsonException();
                settings.Normalize();
                if (version < AppSettings.CurrentVersion)
                {
                    BackupOriginal(source, cancellationToken);
                    await SaveAsync(settings, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Warning = "设置损坏或无法读取、备份。本次更改仅在内存中生效，原文件已保留。";
            }
            return settings;
        }, cancellationToken);

    private void BackupOriginal(byte[] source, CancellationToken cancellationToken)
    {
        var backup = ConfigPath + ".v1.bak";
        if (File.Exists(backup))
        {
            if (File.ReadAllBytes(backup).AsSpan().SequenceEqual(source))
                return;
            backup = $"{ConfigPath}.{Guid.NewGuid():N}.v1.bak";
        }
        Publish(backup, source, overwrite: false, cancellationToken);
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (IsReadOnly)
            return;

        // Snapshot the shared document synchronously on its owning thread. The final
        // exit save uses this same gate and cannot be overwritten by a stale waiter.
        var revision = Interlocked.Increment(ref _revision);
        settings.Normalize();
        var payload = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (revision <= _savedRevision)
                return;
            await Task.Run(() => Publish(ConfigPath, payload, overwrite: true, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            _savedRevision = revision;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private static void Publish(string path, byte[] payload, bool overwrite, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        var owned = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite);
            owned = false;
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private sealed class ClampedByteConverter : JsonConverter<byte>
    {
        public override byte Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number ? (byte)Math.Clamp(reader.GetDouble(), 0, 255) : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, byte value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }
}
