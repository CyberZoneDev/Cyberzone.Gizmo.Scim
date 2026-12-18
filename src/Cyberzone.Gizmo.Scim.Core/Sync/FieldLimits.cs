namespace Cyberzone.Gizmo.Scim.Core.Sync;

/// <summary>
/// Column sizes of the Gizmo v2 User/UserMember tables.
/// </summary>
public static class FieldLimits
{
    public const int Email = 254;
    public const int FirstName = 45;
    public const int LastName = 45;
    public const int MobilePhone = 20;
    public const int AttributeValue = 255;
    public const int AttributeName = 45;
    public const int GroupName = 45;

    /// <summary>
    /// Clips a string to the specified maximum length.
    /// </summary>
    public static string? Clip(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = value!.Trim();
        if (value.Length <= maxLength)
        {
            return value;
        }

        value = value.Substring(0, maxLength);
        if (char.IsHighSurrogate(value[^1]))
        {
            value = value.Substring(0, value.Length - 1);
        }

        value = value.TrimEnd();
        return value.Length == 0 ? null : value;
    }
}
