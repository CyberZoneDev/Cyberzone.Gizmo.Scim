using Cyberzone.Gizmo.Scim.Core.Sync;
using Gizmo.DAL.Entities;
using Gizmo.Server.Services.Repositories;
using Gizmo.Web.Api.Models;
using Microsoft.EntityFrameworkCore;
using ServerService;
using GizmoAttribute = Gizmo.DAL.Entities.Attribute;
using LogCategory = Gizmo.Web.Api.Models.LogCategory;
using LogMessageType = Gizmo.Web.Api.Models.LogMessageType;
using GizmoDbContext = Gizmo.DAL.Contexts.DefaultDbContext;
using DisableEntryType = Gizmo.DAL.Entities.UserMemberDisableEntryType;

namespace Cyberzone.Gizmo.Scim.V3;

/// <summary>
/// Gizmo v3 implementation. Reads go straight to the database (EF Core, SQL Server or PostgreSQL); writes go through
/// the same Service and IUsersService methods the v3 manager uses, so renames move the profile folder, bans are
/// recorded in the user's disable history and connected clients get change events.
/// </summary>
/// <remarks>
/// The store is synchronous like the Core interface; the few async v3 calls are awaited in place
/// (ASP.NET Core has no synchronization context, so this cannot deadlock).
/// </remarks>
internal sealed class GizmoV3UserStore : IGizmoUserStore
{
    private const string BanNote = "Deactivated in Authentik (SCIM)";
    private const string UnbanNote = "Activated in Authentik (SCIM)";

    // Serializes creation of missing Gizmo attributes so concurrent requests cannot race on AttributeAdd.
    private static readonly object AttributeCreateLock = new();

    // Per-request cache: avoids duplicate lookups in one request without going stale if an attribute is recreated.
    private readonly Dictionary<string, int> _attributeIds = new(StringComparer.OrdinalIgnoreCase);

    private readonly Service _service;
    private readonly IUsersService _usersService;
    private readonly string _linkAttribute;

    public GizmoV3UserStore(Service service, IUsersService usersService, ScimSettings settings)
    {
        _service = service;
        _usersService = usersService;
        _linkAttribute = settings.LinkAttributeName;
    }

    public GizmoUserProfile? FindManagedById(int id)
    {
        using var cx = _service.GetDbNonProxyContext();
        var linkId = AttributeId(_linkAttribute);
        var user = ManagedUsers(cx, linkId).SingleOrDefault(x => x.Id == id);
        return user is null ? null : ToProfile(cx, user, linkId);
    }

    public GizmoUserProfile? FindManagedByExternalId(string externalId)
    {
        using var cx = _service.GetDbNonProxyContext();
        var linkId = AttributeId(_linkAttribute);
        var user = ManagedUsers(cx, linkId)
            .Where(x => cx.UserAttribute.Any(a => a.UserId == x.Id && a.AttributeId == linkId && a.Value == externalId))
            .OrderBy(x => x.Id)
            .FirstOrDefault();
        return user is null ? null : ToProfile(cx, user, linkId);
    }

    public int? FindDeletedIdByExternalId(string externalId)
    {
        using var cx = _service.GetDbNonProxyContext();
        var linkId = AttributeId(_linkAttribute);
        return cx.UsersMember.AsNoTracking()
            .Where(x => x.IsDeleted &&
                        cx.UserAttribute.Any(a => a.UserId == x.Id && a.AttributeId == linkId && a.Value == externalId))
            .OrderByDescending(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
    }

    public GizmoUserProfile? FindManagedByUsername(string username)
    {
        using var cx = _service.GetDbNonProxyContext();
        var linkId = AttributeId(_linkAttribute);
        var lower = username.ToLower();
        var user = ManagedUsers(cx, linkId).FirstOrDefault(x => x.Username.ToLower() == lower);
        return user is null ? null : ToProfile(cx, user, linkId);
    }

    public IReadOnlyList<GizmoUserProfile> ListManaged(int skip, int take, out int total)
    {
        using var cx = _service.GetDbNonProxyContext();
        var linkId = AttributeId(_linkAttribute);
        var query = ManagedUsers(cx, linkId);
        total = query.Count();
        var page = query.OrderBy(x => x.Id).Skip(skip).Take(take).ToList();
        return page.Select(x => ToProfile(cx, x, linkId)).ToList();
    }

    public bool IsUsernameTaken(string username, int? exceptUserId)
    {
        using var cx = _service.GetDbNonProxyContext();
        var lower = username.ToLower();
        var except = exceptUserId ?? 0;

        // Deleted users still own their username.
        return cx.UsersMember.AsNoTracking().Any(x => x.Id != except && x.Username.ToLower() == lower);
    }

    public bool IsEmailTaken(string email, int? exceptUserId)
    {
        using var cx = _service.GetDbNonProxyContext();
        var lower = email.ToLower();
        var except = exceptUserId ?? 0;
        return cx.UsersMember.AsNoTracking().Any(x => x.Id != except && x.Email != null && x.Email.ToLower() == lower);
    }

    public int Create(GizmoUserProfile profile)
    {
        // Same path as the manager: validates the name, inserts the user with an empty credential, raises "added".
        var id = _service.UserCrateAsync(new UserAddParameters
        {
            Username = profile.Username,
            Email = profile.Email,
            FirstName = profile.FirstName,
            LastName = profile.LastName,
            MobilePhone = profile.MobilePhone,
            UserGroupId = GetDefaultUserGroupId(),
        }).GetAwaiter().GetResult();

        _service.UserAttributeSetValue(id, AttributeId(_linkAttribute), profile.ExternalId!);
        return id;
    }

    public void UpdateProfile(GizmoUserProfile profile)
    {
        UserMember user;
        using (var cx = _service.GetDbNonProxyContext())
        {
            user = cx.UsersMember.AsNoTracking().Single(x => x.Id == profile.Id);
        }

        // Service.UserUpdate writes every profile column, so start from the stored row and change only
        // the synchronized fields. Group, billing, smart card and deleted state are protected inside UserUpdate.
        user.Username = profile.Username;
        user.Email = profile.Email!;
        user.FirstName = profile.FirstName;
        user.LastName = profile.LastName;
        user.MobilePhone = profile.MobilePhone;

        _service.UserUpdate(user);
    }

    public void SetDisabled(int id, bool disabled)
    {
        // Ban/unban is the v3 way to disable a customer: it also writes the disable history entry with a note.
        if (disabled)
        {
            _usersService.BanAsync(id, new UserBanModel { Note = BanNote }).GetAwaiter().GetResult();
        }
        else
        {
            _usersService.UnBanAsync(id, new UserUnbanModel { Note = UnbanNote }).GetAwaiter().GetResult();
        }
    }

    public bool HasPassword(int id)
    {
        using var cx = _service.GetDbNonProxyContext();
        return cx.Credentials.AsNoTracking().Any(x => x.Id == id && x.Password != null);
    }

    public void SetPassword(int id, string password) => _service.UserPasswordSet(id, password);

    public void Delete(int id) => _service.UserDelete(id);

    public void Undelete(int id) => _service.UserUndelete(id);

    public void SetAttributes(int id, IReadOnlyDictionary<string, string?> attributes)
    {
        foreach (var pair in attributes)
        {
            var attributeId = AttributeId(pair.Key);
            if (pair.Value is null)
            {
                _service.UserAttributeRemove(id, attributeId);
            }
            else
            {
                _service.UserAttributeSetValue(id, attributeId, pair.Value);
            }
        }
    }

    public bool UserGroupExists(int id)
    {
        using var cx = _service.GetDbNonProxyContext();
        return cx.UserGroups.AsNoTracking().Any(x => x.Id == id);
    }

    public int? FindUserGroupIdByName(string name)
    {
        using var cx = _service.GetDbNonProxyContext();
        var lower = name.ToLower();
        return cx.UserGroups.AsNoTracking()
            .Where(x => x.Name.ToLower() == lower)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
    }

    public int GetDefaultUserGroupId()
    {
        using var cx = _service.GetDbNonProxyContext();
        var groupId = cx.UserGroups.AsNoTracking().Where(x => x.IsDefault).Select(x => (int?)x.Id).FirstOrDefault();
        return groupId ??
               throw new InvalidOperationException("Gizmo has no default user group. Mark one user group as default.");
    }

    public void SetUserGroup(int id, int userGroupId) =>
        _usersService.UserGroupSetAsync(id, new UserUserGroupModelUpdate { UserGroupId = userGroupId })
            .GetAwaiter().GetResult();

    private static IQueryable<UserMember> ManagedUsers(GizmoDbContext cx, int linkId) =>
        cx.UsersMember.AsNoTracking().Where(x =>
            !x.IsDeleted && cx.UserAttribute.Any(a => a.UserId == x.Id && a.AttributeId == linkId));

    private static GizmoUserProfile ToProfile(GizmoDbContext cx, UserMember user, int linkId)
    {
        var attributes = (from ua in cx.UserAttribute.AsNoTracking()
            join a in cx.Attributes.AsNoTracking() on ua.AttributeId equals a.Id
            where ua.UserId == user.Id
            select new { ua.AttributeId, a.Name, ua.Value }).ToList();

        var profile = new GizmoUserProfile
        {
            Id = user.Id,
            ExternalId = attributes.FirstOrDefault(x => x.AttributeId == linkId)?.Value,
            Username = user.Username,
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            MobilePhone = user.MobilePhone,
            IsDisabled = user.IsDisabled,
            IsDisabledByScim = user.IsDisabled && IsLatestBanFromScim(cx, user),
            UserGroupId = user.UserGroupId,
            CreatedTime = user.CreatedTime,
            ModifiedTime = user.ModifiedTime,
        };

        foreach (var attribute in attributes.Where(x => x.AttributeId != linkId && x.Value != null))
        {
            profile.Attributes[attribute.Name] = attribute.Value;
        }

        return profile;
    }

    private static bool IsLatestBanFromScim(GizmoDbContext cx, UserMember user)
    {
        if (user.EnableDate is not null || user.DisabledDate is not { } disabledDate)
        {
            return false;
        }

        var latest = cx.UserDisableEntries.AsNoTracking()
            .Where(x => x.UserId == user.Id)
            .OrderByDescending(x => x.Id)
            .Select(x => new { x.Type, x.Note, x.DisableReasonId, x.EnableDate, x.CreatedById, x.CreatedTime })
            .FirstOrDefault();

        // Also match DisabledDate against CreatedTime so a later direct/v2-API ban (which skips UserDisableEntries)
        // cannot be mistaken for an older SCIM ban entry.
        return latest is
               {
                   Type: DisableEntryType.Disable,
                   Note: BanNote,
                   DisableReasonId: null,
                   EnableDate: null,
                   CreatedById: null,
               }
               && Math.Abs((disabledDate - latest.CreatedTime).TotalSeconds) <= 60;
    }

    private int AttributeId(string name)
    {
        if (_attributeIds.TryGetValue(name, out var cached))
        {
            return cached;
        }

        if (TryFindAttributeId(name) is { } existing)
        {
            _attributeIds[name] = existing;
            return existing;
        }

        lock (AttributeCreateLock)
        {
            if (TryFindAttributeId(name) is { } createdByOther)
            {
                _attributeIds[name] = createdByOther;
                return createdByOther;
            }

            var attribute = new GizmoAttribute { Name = name, FriendlyName = name };
            _service.AttributeAdd(attribute);
            _service.LogAdd($"[SCIM] Created Gizmo user attribute '{name}'.", LogCategory.Generic,
                LogMessageType.Information);
            _attributeIds[name] = attribute.Id;
            return attribute.Id;
        }
    }

    private int? TryFindAttributeId(string name)
    {
        using var cx = _service.GetDbNonProxyContext();
        // PostgreSQL compares case-sensitively, attribute names are matched like on SQL Server.
        var lower = name.ToLower();
        return cx.Attributes.AsNoTracking()
            .Where(x => x.Name.ToLower() == lower)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
    }
}
