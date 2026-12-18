using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Cyberzone.Gizmo.Scim.Core.Scim;

namespace Cyberzone.Gizmo.Scim.Core.Sync;

/// <summary>
/// SCIM /Groups semantics and Authentik-to-Gizmo UserGroup synchronization.
/// Persists pushed groups and memberships; whenever a group changes, reconciles affected
/// Gizmo users against <see cref="ScimSettings.GroupMappings"/> in priority order (falling back
/// to Gizmo's default user group when no mapped group matches).
/// </summary>
public sealed class ScimGroupService
{
    private const int MaxPageSize = 200;

    private readonly IGizmoUserStore _users;
    private readonly IScimGroupStore _groups;
    private readonly ScimSettings _settings;
    private readonly Action<string>? _log;

    public ScimGroupService(IGizmoUserStore users, IScimGroupStore groups, ScimSettings settings,
        Action<string>? log = null)
    {
        _users = users;
        _groups = groups;
        _settings = settings;
        _log = log;
    }

    public ScimResponse Get(string id, string baseUrl) => Run(() =>
    {
        var group = _groups.FindById(id) ?? throw ScimException.NotFound($"Group {id} not found.");
        return new ScimResponse(200, ToJson(group, baseUrl));
    });

    public ScimResponse List(string? filter, int? startIndex, int? count, string baseUrl) => Run(() =>
    {
        var parsed = ScimFilter.Parse(filter);
        var start = Math.Max(1, startIndex ?? 1);
        var take = Math.Clamp(count ?? 100, 0, MaxPageSize);

        if (parsed is null)
        {
            var all = _groups.ListAll();
            var page = all.Skip(start - 1).Take(take).Select(x => (JsonNode)ToJson(x, baseUrl)).ToList();
            return ScimResponse.List(page, all.Count, start);
        }

        var match = FindByFilter(parsed);
        if (match is null)
        {
            return ScimResponse.List(Array.Empty<JsonNode>(), 0, start);
        }

        var resources = start == 1 && take > 0 ? new JsonNode[] { ToJson(match, baseUrl) } : Array.Empty<JsonNode>();
        return ScimResponse.List(resources, 1, start);
    });

    public ScimResponse Create(JsonObject body, string baseUrl) => RunLocked(() =>
    {
        var input = ParseGroup(body);
        if (string.IsNullOrWhiteSpace(input.DisplayName))
        {
            throw ScimException.BadRequest("invalidValue", "displayName is required.");
        }

        var now = DateTime.UtcNow;
        var existing = (!string.IsNullOrEmpty(input.ExternalId) ? _groups.FindByExternalId(input.ExternalId!) : null)
                       ?? _groups.FindByDisplayName(input.DisplayName!);

        if (existing is not null)
        {
            var affected = UpdateRecord(existing, input, now);
            ReconcileMembers(affected, () => WithGroup(existing));
            _groups.Save(existing);
            return new ScimResponse(201, ToJson(existing, baseUrl));
        }

        var id = StableId(input.ExternalId ?? input.DisplayName!);
        if (_groups.FindById(id) is not null)
        {
            id = Guid.NewGuid().ToString("N");
        }

        var record = new ScimGroupRecord
        {
            Id = id,
            ExternalId = input.ExternalId,
            DisplayName = input.DisplayName!,
            Members = new HashSet<string>(input.Members, StringComparer.OrdinalIgnoreCase),
            CreatedTime = now,
            ModifiedTime = now,
        };

        ReconcileMembers(record.Members, () => WithGroup(record));
        _groups.Save(record);
        return new ScimResponse(201, ToJson(record, baseUrl));
    });

    public ScimResponse Replace(string id, JsonObject body, string baseUrl) => RunLocked(() =>
    {
        var existing = _groups.FindById(id) ?? throw ScimException.NotFound($"Group {id} not found.");
        var input = ParseGroup(body);
        if (string.IsNullOrWhiteSpace(input.DisplayName))
        {
            throw ScimException.BadRequest("invalidValue", "displayName is required.");
        }

        var affected = UpdateRecord(existing, input, DateTime.UtcNow);
        ReconcileMembers(affected, () => WithGroup(existing));
        _groups.Save(existing);
        return new ScimResponse(200, ToJson(existing, baseUrl));
    });

    public ScimResponse Patch(string id, JsonObject patch, string baseUrl) => RunLocked(() =>
    {
        var existing = _groups.FindById(id) ?? throw ScimException.NotFound($"Group {id} not found.");
        if (ScimUser.GetIgnoreCase(patch, "Operations") is not JsonArray operations)
        {
            throw ScimException.BadRequest("invalidSyntax", "PatchOp must contain Operations.");
        }

        var previousName = existing.DisplayName;
        var previousExternalId = existing.ExternalId;
        var previousMembers = new HashSet<string>(existing.Members, StringComparer.OrdinalIgnoreCase);

        foreach (var operation in operations.OfType<JsonObject>())
        {
            ApplyPatchOperation(existing, operation);
        }

        existing.ModifiedTime = DateTime.UtcNow;

        var identityChanged = !string.Equals(previousName, existing.DisplayName, StringComparison.OrdinalIgnoreCase)
                              || !string.Equals(previousExternalId, existing.ExternalId, StringComparison.OrdinalIgnoreCase);
        var affected = CollectAffectedMembers(previousMembers, existing.Members, identityChanged);
        ReconcileMembers(affected, () => WithGroup(existing));
        _groups.Save(existing);
        return new ScimResponse(200, ToJson(existing, baseUrl));
    });

    public ScimResponse Delete(string id) => RunLocked(() =>
    {
        var existing = _groups.FindById(id) ?? throw ScimException.NotFound($"Group {id} not found.");
        ReconcileMembers(existing.Members, () => WithoutGroup(id));
        _groups.Delete(id);
        return new ScimResponse(204, null);
    });

    /// <summary>
    /// Recomputes and applies the Gizmo user group for a single managed user based on persisted SCIM groups.
    /// Caller must hold <see cref="ScimUserService.WriteLock"/>.
    /// </summary>
    internal void ReconcileUserLocked(int userId)
    {
        var mappings = _settings.ParsedGroupMappings();
        if (mappings.Count == 0)
        {
            return;
        }

        var cache = new ReconcileCache(_users, _groups.ListAll());
        ReconcileUserLocked(userId, mappings, cache);
    }

    private void ReconcileUserLocked(int userId, IReadOnlyList<GroupMapping> mappings, ReconcileCache cache)
    {
        var profile = _users.FindManagedById(userId);
        if (profile is null)
        {
            return;
        }

        var memberKey = userId.ToString(CultureInfo.InvariantCulture);
        var userGroups = cache.AllGroups.Where(g => g.Members.Contains(memberKey)).ToList();

        foreach (var mapping in mappings)
        {
            var matched = userGroups.FirstOrDefault(g => MatchesRule(g, mapping.SourceGroup));
            if (matched is null)
            {
                continue;
            }

            var targetGroupId = cache.ResolveTargetGroupId(mapping.TargetGroup);
            if (targetGroupId is null)
            {
                Log($"Target Gizmo user group '{mapping.TargetGroup}' (mapped from '{mapping.SourceGroup}') was not found; keeping current group for user {profile.Id} '{profile.Username}'.");
                return;
            }

            if (profile.UserGroupId != targetGroupId.Value)
            {
                _users.SetUserGroup(profile.Id, targetGroupId.Value);
                Log($"Moved Gizmo user {profile.Id} '{profile.Username}' to group '{mapping.TargetGroup}' (from SCIM group '{matched.DisplayName}').");
            }

            return;
        }

        var defaultGroupId = cache.GetDefaultUserGroupId();
        if (profile.UserGroupId != defaultGroupId)
        {
            _users.SetUserGroup(profile.Id, defaultGroupId);
            Log($"Moved Gizmo user {profile.Id} '{profile.Username}' to the default Gizmo user group.");
        }
    }

    public static JsonObject ToJson(ScimGroupRecord group, string baseUrl)
    {
        var members = new JsonArray();
        foreach (var memberId in group.Members.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            members.Add(new JsonObject
            {
                ["value"] = memberId,
                ["$ref"] = baseUrl + "/Users/" + memberId,
            });
        }

        var json = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.GroupSchema),
            ["id"] = group.Id,
            ["displayName"] = group.DisplayName,
            ["members"] = members,
            ["meta"] = new JsonObject
            {
                ["resourceType"] = "Group",
                ["location"] = baseUrl + "/Groups/" + group.Id,
                ["created"] = group.CreatedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                ["lastModified"] = group.ModifiedTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            },
        };

        if (!string.IsNullOrEmpty(group.ExternalId))
        {
            json["externalId"] = group.ExternalId;
        }

        return json;
    }

    private void ReconcileMembers(IEnumerable<string> memberIds, Func<IReadOnlyList<ScimGroupRecord>> prospectiveGroups)
    {
        var mappings = _settings.ParsedGroupMappings();
        if (mappings.Count == 0)
        {
            return;
        }

        var userIds = new List<int>();
        foreach (var memberId in memberIds)
        {
            if (int.TryParse(memberId, NumberStyles.None, CultureInfo.InvariantCulture, out var userId))
            {
                userIds.Add(userId);
            }
        }

        if (userIds.Count == 0)
        {
            return;
        }

        var cache = new ReconcileCache(_users, prospectiveGroups());
        foreach (var userId in userIds)
        {
            ReconcileUserLocked(userId, mappings, cache);
        }
    }

    private IReadOnlyList<ScimGroupRecord> WithGroup(ScimGroupRecord updated)
    {
        var result = _groups.ListAll()
            .Where(x => !string.Equals(x.Id, updated.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        result.Add(updated);
        return result;
    }

    private IReadOnlyList<ScimGroupRecord> WithoutGroup(string id) =>
        _groups.ListAll()
            .Where(x => !string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private static HashSet<string> UpdateRecord(ScimGroupRecord existing, ParsedGroup input, DateTime now)
    {
        var previousMembers = new HashSet<string>(existing.Members, StringComparer.OrdinalIgnoreCase);
        var nextExternalId = input.HasExternalId ? input.ExternalId : existing.ExternalId;
        var identityChanged = !string.Equals(existing.DisplayName, input.DisplayName, StringComparison.OrdinalIgnoreCase)
                              || !string.Equals(existing.ExternalId, nextExternalId, StringComparison.OrdinalIgnoreCase);

        existing.DisplayName = input.DisplayName!;
        existing.ExternalId = nextExternalId;

        // Authentik sends PUT /Groups/{id} without "members" when updating group metadata;
        // preserve existing members unless the request explicitly included "members".
        if (input.HasMembers)
        {
            existing.Members = new HashSet<string>(input.Members, StringComparer.OrdinalIgnoreCase);
        }

        existing.ModifiedTime = now;
        return CollectAffectedMembers(previousMembers, existing.Members, identityChanged);
    }

    private static HashSet<string> CollectAffectedMembers(HashSet<string> previous, HashSet<string> current,
        bool identityChanged)
    {
        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (identityChanged)
        {
            affected.UnionWith(previous);
            affected.UnionWith(current);
            return affected;
        }

        foreach (var member in previous)
        {
            if (!current.Contains(member))
            {
                affected.Add(member);
            }
        }

        foreach (var member in current)
        {
            if (!previous.Contains(member))
            {
                affected.Add(member);
            }
        }

        return affected;
    }

    private static void ApplyPatchOperation(ScimGroupRecord group, JsonObject operation)
    {
        var op = GetStringOrThrow(ScimUser.GetIgnoreCase(operation, "op"), "op")?.ToLowerInvariant();
        var path = GetStringOrThrow(ScimUser.GetIgnoreCase(operation, "path"), "path");
        var value = ScimUser.GetIgnoreCase(operation, "value");

        if (op is not ("add" or "replace" or "remove"))
        {
            throw ScimException.BadRequest("invalidSyntax", $"Unsupported patch op '{op}'.");
        }

        if (string.IsNullOrEmpty(path))
        {
            if (op == "remove")
            {
                throw ScimException.BadRequest("noTarget", "Remove operation needs a path.");
            }

            if (value is not JsonObject values)
            {
                throw ScimException.BadRequest("invalidValue", "Operation without path needs an object value.");
            }

            foreach (var pair in values)
            {
                ApplyPathOperation(group, op, pair.Key, pair.Value);
            }

            return;
        }

        ApplyPathOperation(group, op, path!, value);
    }

    private static void ApplyPathOperation(ScimGroupRecord group, string op, string path, JsonNode? value)
    {
        if (string.Equals(path, "displayName", StringComparison.OrdinalIgnoreCase))
        {
            if (op is "add" or "replace")
            {
                var name = NodeToString(value)?.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    throw ScimException.BadRequest("invalidValue", "displayName cannot be empty.");
                }

                group.DisplayName = name;
            }

            return;
        }

        if (string.Equals(path, "externalId", StringComparison.OrdinalIgnoreCase))
        {
            group.ExternalId = op == "remove" ? null : TrimOrNull(NodeToString(value));
            return;
        }

        if (string.Equals(path, "members", StringComparison.OrdinalIgnoreCase))
        {
            switch (op)
            {
                case "add":
                    foreach (var member in ExtractMembers(value))
                    {
                        group.Members.Add(member);
                    }

                    break;

                case "replace":
                    group.Members = new HashSet<string>(ExtractMembers(value), StringComparer.OrdinalIgnoreCase);
                    break;

                case "remove":
                    if (value is null)
                    {
                        group.Members.Clear();
                    }
                    else
                    {
                        foreach (var member in ExtractMembers(value))
                        {
                            group.Members.Remove(member);
                        }
                    }

                    break;
            }

            return;
        }

        if (path.StartsWith("members[", StringComparison.OrdinalIgnoreCase))
        {
            var close = path.IndexOf(']');
            if (close < 0)
            {
                throw ScimException.BadRequest("invalidPath", $"Invalid path '{path}'.");
            }

            var filter = ScimFilter.Parse(path.Substring("members[".Length, close - "members[".Length))
                         ?? throw ScimException.BadRequest("invalidPath", $"Invalid path '{path}'.");
            if (!filter.Is("value"))
            {
                throw ScimException.BadRequest("invalidPath", $"Unsupported members filter '{path}'.");
            }

            if (op == "remove")
            {
                group.Members.Remove(filter.Value);
            }
            else if (op is "add" or "replace")
            {
                var member = ExtractMembers(value).FirstOrDefault() ?? filter.Value;
                if (op == "replace" && !string.Equals(member, filter.Value, StringComparison.OrdinalIgnoreCase))
                {
                    group.Members.Remove(filter.Value);
                }

                if (!string.IsNullOrWhiteSpace(member))
                {
                    group.Members.Add(member);
                }
            }
        }
    }

    private ScimGroupRecord? FindByFilter(ScimFilter filter)
    {
        if (filter.Is("id"))
        {
            return _groups.FindById(filter.Value);
        }

        if (filter.Is("externalId"))
        {
            return _groups.FindByExternalId(filter.Value);
        }

        if (filter.Is("displayName"))
        {
            return _groups.FindByDisplayName(filter.Value);
        }

        throw ScimException.BadRequest("invalidFilter", $"Filtering by '{filter.Attribute}' is not supported.");
    }

    private static bool MatchesRule(ScimGroupRecord group, string sourceGroup) =>
        string.Equals(group.DisplayName, sourceGroup, StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrEmpty(group.ExternalId)
            && string.Equals(group.ExternalId, sourceGroup, StringComparison.OrdinalIgnoreCase));

    private static ParsedGroup ParseGroup(JsonObject body)
    {
        var hasExternalId = HasKeyIgnoreCase(body, "externalId");
        var hasMembers = HasKeyIgnoreCase(body, "members");
        return new ParsedGroup(
            DisplayName: TrimOrNull(NodeToString(ScimUser.GetIgnoreCase(body, "displayName"))),
            HasExternalId: hasExternalId,
            ExternalId: TrimOrNull(NodeToString(ScimUser.GetIgnoreCase(body, "externalId"))),
            HasMembers: hasMembers,
            Members: hasMembers ? ExtractMembers(ScimUser.GetIgnoreCase(body, "members")) : new List<string>());
    }

    private static List<string> ExtractMembers(JsonNode? node)
    {
        var result = new List<string>();
        if (node is null)
        {
            return result;
        }

        if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                AddMember(item, result);
            }
        }
        else
        {
            AddMember(node, result);
        }

        return result;
    }

    private static void AddMember(JsonNode? node, List<string> target)
    {
        string? value = node switch
        {
            JsonObject obj => NodeToString(ScimUser.GetIgnoreCase(obj, "value")),
            JsonValue => NodeToString(node),
            _ => null,
        };

        var trimmed = TrimOrNull(value);
        if (trimmed is not null)
        {
            target.Add(trimmed);
        }
    }

    private static bool HasKeyIgnoreCase(JsonObject obj, string key) =>
        obj.Any(pair => string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase));

    private static string? GetStringOrThrow(JsonNode? node, string fieldName)
    {
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return text;
        }

        throw ScimException.BadRequest("invalidSyntax", $"Patch operation '{fieldName}' must be a string.");
    }

    private static string? NodeToString(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString(),
        _ => null,
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value!.Trim();

    private static string StableId(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).Substring(0, 32).ToLowerInvariant();

    private void Log(string message) => _log?.Invoke(message);

    private static ScimResponse Run(Func<ScimResponse> action)
    {
        try
        {
            return action();
        }
        catch (ScimException exception)
        {
            return ScimResponse.FromException(exception);
        }
    }

    private static ScimResponse RunLocked(Func<ScimResponse> action)
    {
        ScimUserService.WriteLock.Wait();
        try
        {
            return Run(action);
        }
        finally
        {
            ScimUserService.WriteLock.Release();
        }
    }

    private sealed class ReconcileCache
    {
        private readonly IGizmoUserStore _users;
        private readonly Dictionary<string, int?> _resolvedTargets = new(StringComparer.OrdinalIgnoreCase);
        private int? _defaultGroupId;

        public ReconcileCache(IGizmoUserStore users, IReadOnlyList<ScimGroupRecord> allGroups)
        {
            _users = users;
            AllGroups = allGroups;
        }

        public IReadOnlyList<ScimGroupRecord> AllGroups { get; }

        public int? ResolveTargetGroupId(string target)
        {
            if (_resolvedTargets.TryGetValue(target, out var cached))
            {
                return cached;
            }

            var resolved = int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                           && id > 0
                           && _users.UserGroupExists(id)
                ? id
                : _users.FindUserGroupIdByName(target);
            _resolvedTargets[target] = resolved;
            return resolved;
        }

        public int GetDefaultUserGroupId() => _defaultGroupId ??= _users.GetDefaultUserGroupId();
    }

    private sealed record ParsedGroup(
        string? DisplayName,
        bool HasExternalId,
        string? ExternalId,
        bool HasMembers,
        List<string> Members);
}
