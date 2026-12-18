using System.Text.Json;

namespace Cyberzone.Gizmo.Scim.V2.Infrastructure;

/// <summary>
/// Tracks user ids disabled by SCIM in Gizmo v2 (which lacks v3's UserDisableEntries ban history),
/// so ActiveSyncMode.OnlyScim does not unban users disabled manually by a club operator.
/// </summary>
internal sealed class ScimBanTracker
{
    private readonly string _filePath;
    private readonly object _sync = new();
    private HashSet<int>? _ids;

    public ScimBanTracker(string filePath) => _filePath = filePath;

    public bool Contains(int userId)
    {
        lock (_sync)
        {
            return LoadLocked().Contains(userId);
        }
    }

    public void Mark(int userId, bool disabledByScim)
    {
        lock (_sync)
        {
            var ids = LoadLocked();
            var changed = disabledByScim ? ids.Add(userId) : ids.Remove(userId);
            if (!changed)
            {
                return;
            }

            try
            {
                PersistLocked(ids);
            }
            catch
            {
                if (disabledByScim)
                {
                    ids.Remove(userId);
                }
                else
                {
                    ids.Add(userId);
                }

                throw;
            }
        }
    }

    private HashSet<int> LoadLocked()
    {
        if (_ids is not null)
        {
            return _ids;
        }

        var loaded = new HashSet<int>();
        if (File.Exists(_filePath))
        {
            var text = File.ReadAllText(_filePath);
            if (!string.IsNullOrWhiteSpace(text))
            {
                var list = JsonSerializer.Deserialize<List<int>>(text);
                if (list is not null)
                {
                    loaded.UnionWith(list);
                }
            }
        }

        _ids = loaded;
        return _ids;
    }

    private void PersistLocked(HashSet<int> ids)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(ids.OrderBy(x => x).ToList()));
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
