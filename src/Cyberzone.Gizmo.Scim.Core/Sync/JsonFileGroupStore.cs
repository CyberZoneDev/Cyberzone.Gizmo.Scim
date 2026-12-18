using System.Text.Json;

namespace Cyberzone.Gizmo.Scim.Core.Sync;

/// <summary>
/// Persists SCIM group memberships in a single JSON file using atomic temp-file replacement.
/// </summary>
public sealed class JsonFileGroupStore : IScimGroupStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;
    private readonly object _sync = new();
    private Dictionary<string, ScimGroupRecord>? _groups;

    public JsonFileGroupStore(string filePath)
    {
        _filePath = filePath;
    }

    public IReadOnlyList<ScimGroupRecord> ListAll()
    {
        lock (_sync)
        {
            return LoadLocked().Values
                .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Clone())
                .ToList();
        }
    }

    public ScimGroupRecord? FindById(string id)
    {
        lock (_sync)
        {
            return LoadLocked().TryGetValue(id, out var group) ? group.Clone() : null;
        }
    }

    public ScimGroupRecord? FindByExternalId(string externalId)
    {
        lock (_sync)
        {
            var match = LoadLocked().Values.FirstOrDefault(x =>
                !string.IsNullOrEmpty(x.ExternalId)
                && string.Equals(x.ExternalId, externalId, StringComparison.OrdinalIgnoreCase));
            return match?.Clone();
        }
    }

    public ScimGroupRecord? FindByDisplayName(string displayName)
    {
        lock (_sync)
        {
            var match = LoadLocked().Values.FirstOrDefault(x =>
                string.Equals(x.DisplayName, displayName, StringComparison.OrdinalIgnoreCase));
            return match?.Clone();
        }
    }

    public void Save(ScimGroupRecord group)
    {
        lock (_sync)
        {
            var groups = LoadLocked();
            var hadPrevious = groups.TryGetValue(group.Id, out var previous);
            groups[group.Id] = group.Clone();
            try
            {
                PersistLocked(groups);
            }
            catch
            {
                if (hadPrevious)
                {
                    groups[group.Id] = previous!;
                }
                else
                {
                    groups.Remove(group.Id);
                }

                throw;
            }
        }
    }

    public bool Delete(string id)
    {
        lock (_sync)
        {
            var groups = LoadLocked();
            if (!groups.TryGetValue(id, out var previous))
            {
                return false;
            }

            groups.Remove(id);
            try
            {
                PersistLocked(groups);
            }
            catch
            {
                groups[id] = previous;
                throw;
            }

            return true;
        }
    }

    private Dictionary<string, ScimGroupRecord> LoadLocked()
    {
        if (_groups is not null)
        {
            return _groups;
        }

        var loaded = new Dictionary<string, ScimGroupRecord>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_filePath))
        {
            _groups = loaded;
            return _groups;
        }

        var text = File.ReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(text))
        {
            _groups = loaded;
            return _groups;
        }

        var snapshot = JsonSerializer.Deserialize<GroupStoreSnapshot>(text, JsonOptions);
        if (snapshot?.Groups is not null)
        {
            foreach (var item in snapshot.Groups)
            {
                if (string.IsNullOrWhiteSpace(item.Id))
                {
                    continue;
                }

                loaded[item.Id] = new ScimGroupRecord
                {
                    Id = item.Id,
                    ExternalId = item.ExternalId,
                    DisplayName = item.DisplayName ?? string.Empty,
                    Members = new HashSet<string>(item.Members ?? new List<string>(), StringComparer.OrdinalIgnoreCase),
                    CreatedTime = item.CreatedTime,
                    ModifiedTime = item.ModifiedTime,
                };
            }
        }

        _groups = loaded;
        return _groups;
    }

    private void PersistLocked(Dictionary<string, ScimGroupRecord> groups)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var snapshot = new GroupStoreSnapshot
        {
            Groups = groups.Values
                .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                .Select(x => new StoredGroup
                {
                    Id = x.Id,
                    ExternalId = x.ExternalId,
                    DisplayName = x.DisplayName,
                    Members = x.Members.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList(),
                    CreatedTime = x.CreatedTime,
                    ModifiedTime = x.ModifiedTime,
                })
                .ToList(),
        };

        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }

    private sealed class GroupStoreSnapshot
    {
        public List<StoredGroup>? Groups { get; set; }
    }

    private sealed class StoredGroup
    {
        public string Id { get; set; } = string.Empty;
        public string? ExternalId { get; set; }
        public string? DisplayName { get; set; }
        public List<string>? Members { get; set; }
        public DateTime CreatedTime { get; set; }
        public DateTime ModifiedTime { get; set; }
    }
}
