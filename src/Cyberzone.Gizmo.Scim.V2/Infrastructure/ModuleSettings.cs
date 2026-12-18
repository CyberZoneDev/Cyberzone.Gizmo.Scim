using System.Text.Json;
using System.Text.Json.Serialization;
using Cyberzone.Gizmo.Scim.Core.Sync;

namespace Cyberzone.Gizmo.Scim.V2.Infrastructure;

/// <summary>
/// Reads Cyberzone.Gizmo.Scim.V2.json from the folder of the plugin DLL and re-reads it when the file changes,
/// so the token can be rotated without restarting the Gizmo server.
/// </summary>
internal static class ModuleSettings
{
    private static readonly object Sync = new();
    private static ScimSettings? _cached;
    private static DateTime _cachedWriteTime;

    public static string FileName { get; } = typeof(ModuleSettings).Assembly.GetName().Name + ".json";

    public static string FilePath { get; } = Path.Combine(
        Path.GetDirectoryName(typeof(ModuleSettings).Assembly.Location) ?? AppContext.BaseDirectory,
        FileName);

    public static IScimGroupStore GroupStore { get; } = new JsonFileGroupStore(Path.Combine(
        Path.GetDirectoryName(typeof(ModuleSettings).Assembly.Location) ?? AppContext.BaseDirectory,
        typeof(ModuleSettings).Assembly.GetName().Name + ".groups.json"));

    public static ScimBanTracker BanTracker { get; } = new(Path.Combine(
        Path.GetDirectoryName(typeof(ModuleSettings).Assembly.Location) ?? AppContext.BaseDirectory,
        typeof(ModuleSettings).Assembly.GetName().Name + ".bans.json"));

    /// <summary>
    /// Current settings, or null when the settings file is missing or invalid.
    /// </summary>
    public static ScimSettings? Current
    {
        get
        {
            lock (Sync)
            {
                if (!File.Exists(FilePath))
                {
                    _cached = null;
                    return null;
                }

                var writeTime = File.GetLastWriteTimeUtc(FilePath);
                if (_cached is null || writeTime != _cachedWriteTime)
                {
                    var loaded = JsonSerializer.Deserialize<ScimSettings>(
                        File.ReadAllText(FilePath),
                        new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip,
                            AllowTrailingCommas = true,
                            Converters = { new JsonStringEnumConverter() },
                        });
                    if (loaded is not null)
                    {
                        loaded.BearerToken = (loaded.BearerToken ?? string.Empty).Trim();
                        loaded.PublicBaseUrl = string.IsNullOrWhiteSpace(loaded.PublicBaseUrl)
                            ? null
                            : loaded.PublicBaseUrl.Trim();
                        loaded.Validate();
                    }

                    _cached = loaded;
                    _cachedWriteTime = writeTime;
                }

                return _cached;
            }
        }
    }
}
