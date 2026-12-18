namespace Cyberzone.Gizmo.Scim.Core.Sync;

/// <summary>
/// Maps an identity-provider group (by displayName or externalId) to a Gizmo UserGroup (by numeric Id or Name).
/// </summary>
public sealed class GroupMapping
{
    public GroupMapping(string sourceGroup, string targetGroup)
    {
        SourceGroup = sourceGroup;
        TargetGroup = targetGroup;
    }

    /// <summary>
    /// Authentik / SCIM group displayName or externalId (matched case-insensitively).
    /// </summary>
    public string SourceGroup { get; }

    /// <summary>
    /// Target Gizmo UserGroup numeric Id or Name (matched case-insensitively).
    /// </summary>
    public string TargetGroup { get; }

    /// <summary>
    /// Parses a rule in the form "SourceGroup=TargetGroup" (target may be a Gizmo UserGroup Id or Name)
    /// or shorthand "GroupName" (maps to the same name).
    /// </summary>
    public static GroupMapping Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException("GroupMappings cannot contain an empty rule.");
        }

        var text = raw.Trim();
        var separator = text.LastIndexOf('=');
        string source;
        string target;

        if (separator < 0)
        {
            source = text;
            target = text;
        }
        else
        {
            source = text.Substring(0, separator).Trim();
            target = text.Substring(separator + 1).Trim();
            if (source.Length == 0 || target.Length == 0)
            {
                throw new InvalidOperationException(
                    $"GroupMappings rule '{raw}' must be 'AuthentikGroup=GizmoGroup' or 'GroupName'.");
            }
        }

        if (target.Length > FieldLimits.GroupName)
        {
            throw new InvalidOperationException(
                $"GroupMappings target '{target}' cannot exceed {FieldLimits.GroupName} characters.");
        }

        return new GroupMapping(source, target);
    }
}
