namespace Cyberzone.Gizmo.Scim.Core.Sync;

/// <summary>
/// Controls how SCIM User "active" synchronizes with Gizmo user bans / disabled state.
/// </summary>
public enum ActiveSyncMode
{
    /// <summary>
    /// Sync active=false (ban/disable) and active=true (unban/enable),
    /// but only unban users that were disabled by SCIM. Operator and external bans are preserved.
    /// </summary>
    OnlyScim,

    /// <summary>
    /// Mirror SCIM active directly onto Gizmo IsDisabled: active=true unbans any ban, including operator bans.
    /// </summary>
    Full,

    /// <summary>
    /// Do not change Gizmo IsDisabled when syncing SCIM active on POST/PUT/PATCH.
    /// </summary>
    Ignore,
}
