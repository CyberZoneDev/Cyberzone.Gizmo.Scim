namespace Cyberzone.Gizmo.Scim.Core.Sync;

/// <summary>
/// Persisted state of a SCIM Group resource pushed by the identity provider.
/// </summary>
public sealed class ScimGroupRecord
{
    public string Id { get; set; } = string.Empty;

    public string? ExternalId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// SCIM user ids (stringified Gizmo user ids) currently in this group.
    /// </summary>
    public HashSet<string> Members { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public DateTime CreatedTime { get; set; }

    public DateTime ModifiedTime { get; set; }

    public ScimGroupRecord Clone() => new()
    {
        Id = Id,
        ExternalId = ExternalId,
        DisplayName = DisplayName,
        Members = new HashSet<string>(Members, StringComparer.OrdinalIgnoreCase),
        CreatedTime = CreatedTime,
        ModifiedTime = ModifiedTime,
    };
}
