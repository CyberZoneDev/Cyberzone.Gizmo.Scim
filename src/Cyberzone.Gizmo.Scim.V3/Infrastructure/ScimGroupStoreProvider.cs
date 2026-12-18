using Cyberzone.Gizmo.Scim.Core.Sync;
using ServerService;

namespace Cyberzone.Gizmo.Scim.V3.Infrastructure;

/// <summary>
/// Holds the singleton JSON-backed SCIM group store inside the integration's persistent data directory.
/// </summary>
internal static class ScimGroupStoreProvider
{
    private static readonly object Sync = new();
    private static string? _dataDirectory;
    private static JsonFileGroupStore? _store;

    public static void Configure(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return;
        }

        lock (Sync)
        {
            if (string.Equals(_dataDirectory, dataDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _dataDirectory = dataDirectory;
            _store = new JsonFileGroupStore(Path.Combine(dataDirectory, "scim-groups.json"));
        }
    }

    public static IScimGroupStore Current
    {
        get
        {
            lock (Sync)
            {
                if (_store is null)
                {
                    var dir = _dataDirectory ?? Path.Combine(Service.MOUNT_PATH, "plugins-data", "cyberzone-scim");
                    _store = new JsonFileGroupStore(Path.Combine(dir, "scim-groups.json"));
                }

                return _store;
            }
        }
    }
}
