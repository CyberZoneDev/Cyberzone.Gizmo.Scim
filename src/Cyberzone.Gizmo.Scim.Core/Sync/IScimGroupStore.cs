namespace Cyberzone.Gizmo.Scim.Core.Sync;

/// <summary>
/// Persists SCIM group definitions and memberships so multi-group priority and fallbacks survive restarts.
/// </summary>
public interface IScimGroupStore
{
    IReadOnlyList<ScimGroupRecord> ListAll();

    ScimGroupRecord? FindById(string id);

    ScimGroupRecord? FindByExternalId(string externalId);

    ScimGroupRecord? FindByDisplayName(string displayName);

    void Save(ScimGroupRecord group);

    bool Delete(string id);
}
