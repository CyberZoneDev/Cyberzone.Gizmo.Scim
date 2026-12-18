using Cyberzone.Gizmo.Scim.Core.Sync;

namespace Cyberzone.Gizmo.Scim.Core.Tests;

internal sealed class InMemoryGroupStore : IScimGroupStore
{
    private readonly Dictionary<string, ScimGroupRecord> _groups = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ScimGroupRecord> ListAll() =>
        _groups.Values
            .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Clone())
            .ToList();

    public ScimGroupRecord? FindById(string id) =>
        _groups.TryGetValue(id, out var group) ? group.Clone() : null;

    public ScimGroupRecord? FindByExternalId(string externalId) =>
        _groups.Values.FirstOrDefault(x =>
            !string.IsNullOrEmpty(x.ExternalId)
            && string.Equals(x.ExternalId, externalId, StringComparison.OrdinalIgnoreCase))?.Clone();

    public ScimGroupRecord? FindByDisplayName(string displayName) =>
        _groups.Values.FirstOrDefault(x =>
            string.Equals(x.DisplayName, displayName, StringComparison.OrdinalIgnoreCase))?.Clone();

    public void Save(ScimGroupRecord group) => _groups[group.Id] = group.Clone();

    public bool Delete(string id) => _groups.Remove(id);
}
