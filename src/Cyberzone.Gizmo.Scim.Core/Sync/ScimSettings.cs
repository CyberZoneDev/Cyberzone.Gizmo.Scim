namespace Cyberzone.Gizmo.Scim.Core.Sync;

public sealed class ScimSettings
{
    /// <summary>
    /// Static token configured in the Authentik SCIM provider (Authorization: Bearer ...).
    /// </summary>
    public string BearerToken { get; set; } = string.Empty;

    /// <summary>
    /// Name of the Gizmo user attribute that stores the SCIM externalId.
    /// </summary>
    public string LinkAttributeName { get; set; } = "AuthentikId";

    /// <summary>
    /// Gizmo attributes that may be set through the extension schema.
    /// Empty list means no attributes are synchronized.
    /// </summary>
    public List<string> AllowedAttributes { get; set; } = new();

    /// <summary>
    /// Ordered Authentik-to-Gizmo group mapping rules ("AuthentikGroup=GizmoGroup" or "GroupName").
    /// First matching rule wins; users with no matching group fall back to Gizmo's default user group.
    /// Empty list disables group synchronization.
    /// </summary>
    public List<string> GroupMappings { get; set; } = new();

    /// <summary>
    /// Public URL of the SCIM endpoint as Authentik sees it (behind the reverse proxy),
    /// for example https://gizmo.example.com/scim/v2. Empty = taken from the request.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>
    /// When the email already belongs to another Gizmo user: false = leave email empty, true = reject with 409.
    /// </summary>
    public bool RejectDuplicateEmail { get; set; }

    /// <summary>
    /// What DELETE /Users/{id} does: Disable (default) or Delete (Gizmo soft delete, removes the profile folder).
    /// </summary>
    public DeleteMode DeleteMode { get; set; } = DeleteMode.Disable;

    /// <summary>
    /// How SCIM "active" maps to Gizmo user bans: OnlyScim (default, preserves operator/external bans),
    /// Full (unbans any ban on active=true), or Ignore (does not touch bans on user sync).
    /// </summary>
    public ActiveSyncMode ActiveSyncMode { get; set; } = ActiveSyncMode.OnlyScim;

    /// <summary>
    /// Give users without a password a random one nobody knows. Gizmo lets a customer without a password
    /// log in with any password, so false leaves synced accounts open to anyone who knows the username.
    /// </summary>
    public bool SetRandomPassword { get; set; } = true;

    /// <summary>
    /// Parses <see cref="GroupMappings"/> in priority order, deduplicating by source group (first rule wins).
    /// </summary>
    public IReadOnlyList<GroupMapping> ParsedGroupMappings()
    {
        if (GroupMappings is null || GroupMappings.Count == 0)
        {
            return Array.Empty<GroupMapping>();
        }

        var result = new List<GroupMapping>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in GroupMappings)
        {
            var mapping = GroupMapping.Parse(raw);
            if (seen.Add(mapping.SourceGroup))
            {
                result.Add(mapping);
            }
        }

        return result;
    }

    /// <summary>
    /// Checks attribute names and group mapping rules against Gizmo constraints.
    /// </summary>
    public void Validate()
    {
        ValidateAttributeName(LinkAttributeName, nameof(LinkAttributeName));
        if (AllowedAttributes is not null)
        {
            foreach (var name in AllowedAttributes)
            {
                ValidateAttributeName(name, nameof(AllowedAttributes));
            }
        }

        if (GroupMappings is not null)
        {
            foreach (var rule in GroupMappings)
            {
                GroupMapping.Parse(rule);
            }
        }

        if (!Enum.IsDefined(DeleteMode))
        {
            throw new InvalidOperationException($"{nameof(DeleteMode)} has invalid value '{DeleteMode}'.");
        }

        if (!Enum.IsDefined(ActiveSyncMode))
        {
            throw new InvalidOperationException($"{nameof(ActiveSyncMode)} has invalid value '{ActiveSyncMode}'.");
        }
    }

    private static void ValidateAttributeName(string? name, string settingName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException($"{settingName} cannot be empty.");
        }

        if (name.Any(char.IsWhiteSpace))
        {
            throw new InvalidOperationException(
                $"{settingName} contains '{name}': Gizmo attribute names cannot contain whitespace.");
        }

        if (name.Length > FieldLimits.AttributeName)
        {
            throw new InvalidOperationException(
                $"{settingName} contains '{name}': Gizmo attribute names cannot exceed {FieldLimits.AttributeName} characters.");
        }
    }
}
