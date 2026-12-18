using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Cyberzone.Gizmo.Scim.Core.Sync;
using Gizmo.Extensibility.Abstractions;

namespace Cyberzone.Gizmo.Scim.V3.Infrastructure;

/// <summary>
/// Integration settings edited in Gizmo (Integrations, stored in ConfigJson) and reloaded without a restart.
/// Flat values only: the integration form has no list editor, so attribute names are comma-separated.
/// </summary>
public sealed class ScimIntegrationOptions
{
    [Name("Bearer token")]
    [ExtendedDescription("Token configured in the Authentik SCIM provider. Empty token disables the endpoint (503).")]
    [ModuleConfigSensitive]
    [Required]
    public string BearerToken { get; set; } = string.Empty;

    [Name("Link attribute")]
    [ExtendedDescription("Gizmo user attribute that stores the SCIM externalId (Authentik user uid). Created if missing.")]
    [DefaultValue("AuthentikId")]
    public string LinkAttributeName { get; set; } = "AuthentikId";

    [Name("Allowed attributes")]
    [ExtendedDescription("Comma-separated Gizmo attribute names Authentik may write through the extension schema.")]
    public string AllowedAttributes { get; set; } = string.Empty;

    [Name("Group mappings")]
    [ExtendedDescription("Ordered Authentik-to-Gizmo group rules separated by commas, semicolons or newlines (e.g. 'Staff=2; <uuid>=5; VIP=VIP Customers; Gold'). Source: displayName or externalId; target: Gizmo group Id or name. First match wins; empty disables group sync.")]
    public string GroupMappings { get; set; } = string.Empty;

    [Name("Public base URL")]
    [ExtendedDescription("External URL of /scim/v2 behind the reverse proxy, used in meta.location. Empty = taken from the request.")]
    public string PublicBaseUrl { get; set; } = string.Empty;

    [Name("Reject duplicate email")]
    [ExtendedDescription("On: 409 when the email belongs to another user. Off: the user is saved without email.")]
    [DefaultValue(false)]
    public bool RejectDuplicateEmail { get; set; }

    [Name("Delete mode")]
    [ExtendedDescription("What DELETE does: Disable (ban), or Delete (Gizmo soft delete, also removes the profile folder).")]
    [DefaultValue(DeleteMode.Disable)]
    public DeleteMode DeleteMode { get; set; } = DeleteMode.Disable;

    [Name("Active sync mode")]
    [ExtendedDescription("How SCIM 'active' maps to Gizmo bans: OnlyScim (default, never unbans operator/external bans), Full (unbans any ban), or Ignore (does not change bans on user sync).")]
    [DefaultValue(ActiveSyncMode.OnlyScim)]
    public ActiveSyncMode ActiveSyncMode { get; set; } = ActiveSyncMode.OnlyScim;

    [Name("Set random password")]
    [ExtendedDescription("Give synced users without a password a random one. Off: they can log in with an empty password.")]
    [DefaultValue(true)]
    public bool SetRandomPassword { get; set; } = true;

    public ScimSettings ToSettings()
    {
        var settings = new ScimSettings
        {
            BearerToken = (BearerToken ?? string.Empty).Trim(),
            LinkAttributeName = string.IsNullOrWhiteSpace(LinkAttributeName) ? "AuthentikId" : LinkAttributeName.Trim(),
            AllowedAttributes = (AllowedAttributes ?? string.Empty)
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            GroupMappings = (GroupMappings ?? string.Empty)
                .Split(new[] { ',', ';', '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList(),
            PublicBaseUrl = string.IsNullOrWhiteSpace(PublicBaseUrl) ? null : PublicBaseUrl.Trim(),
            RejectDuplicateEmail = RejectDuplicateEmail,
            DeleteMode = DeleteMode,
            ActiveSyncMode = ActiveSyncMode,
            SetRandomPassword = SetRandomPassword,
        };
        settings.Validate();
        return settings;
    }
}
