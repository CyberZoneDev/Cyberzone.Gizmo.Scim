using Cyberzone.Gizmo.Scim.Core.Sync;
using Cyberzone.Gizmo.Scim.V2.Infrastructure;
using Gizmo.DAL.Entities;
using ServerService;
using SharedLib;
using GizmoAttribute = Gizmo.DAL.Entities.Attribute;
using GizmoDbContext = Gizmo.DAL.Contexts.DefaultDbContext;

namespace Cyberzone.Gizmo.Scim.V2;

/// <summary>
/// Gizmo v2 implementation. Reads go straight to the database; writes go through the same
/// Service methods the operator console uses (UserCreate, UserUpdate, UserDisable, UserDelete, UserAttribute*),
/// so renames move the user profile folder and connected clients get change events.
/// </summary>
internal sealed class GizmoV2UserStore : IGizmoUserStore
{
    // Serializes creation of missing Gizmo attributes so concurrent requests cannot race on AttributeAdd.
    private static readonly object AttributeCreateLock = new();

    // Per-request cache: avoids duplicate lookups in one request without going stale if an attribute is recreated.
    private readonly Dictionary<string, int> _attributeIds = new(StringComparer.OrdinalIgnoreCase);

    private readonly Service _service;
    private readonly string _linkAttribute;

    public GizmoV2UserStore(Service service, ScimSettings settings)
    {
        _service = service;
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

        // Deleted users still own their username (unique index UQ_Username).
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
        var user = new UserMember
        {
            Username = profile.Username,
            Email = profile.Email,
            FirstName = profile.FirstName,
            LastName = profile.LastName,
            MobilePhone = profile.MobilePhone,
            UserGroupId = GetDefaultUserGroupId(),
        };

        // Same path as the operator console: inserts the user with an empty credential and raises the "added" event.
        _service.UserCreate(user);

        _service.UserAttributeSetValue(user.Id, AttributeId(_linkAttribute), profile.ExternalId!);
        return user.Id;
    }

    public void UpdateProfile(GizmoUserProfile profile)
    {
        UserMember current;
        using (var cx = _service.GetDbNonProxyContext())
        {
            current = cx.UsersMember.AsNoTracking().Single(x => x.Id == profile.Id);
        }

        // Service.UserUpdate writes every profile column,
        // so start from the stored values and change only the synchronized fields.
        // Group, billing, disabled state and smart card are protected inside UserUpdate itself.
        var user = new UserMember
        {
            Id = current.Id,
            Guid = current.Guid,
            UserGroupId = current.UserGroupId,
            IsNegativeBalanceAllowed = current.IsNegativeBalanceAllowed,
            IsPersonalInfoRequested = current.IsPersonalInfoRequested,
            BillingOptions = current.BillingOptions,
            EnableDate = current.EnableDate,
            DisabledDate = current.DisabledDate,
            BirthDate = current.BirthDate,
            Address = current.Address,
            City = current.City,
            Country = current.Country,
            PostCode = current.PostCode,
            Phone = current.Phone,
            Sex = current.Sex,
            IsDeleted = current.IsDeleted,
            IsDisabled = current.IsDisabled,
            SmartCardUID = current.SmartCardUID,
            Identification = current.Identification,
            CreatedById = current.CreatedById,
            CreatedTime = current.CreatedTime,

            Username = profile.Username,
            Email = profile.Email,
            FirstName = profile.FirstName,
            LastName = profile.LastName,
            MobilePhone = profile.MobilePhone,
        };

        _service.UserUpdate(user);
    }

    public void SetDisabled(int id, bool disabled)
    {
        _service.UserDisable(id, disabled);
        ModuleSettings.BanTracker.Mark(id, disabled);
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

    public void SetUserGroup(int id, int userGroupId) => _service.UserGroupSet(id, userGroupId);

    private static IQueryable<UserMember> ManagedUsers(GizmoDbContext cx, int linkId) =>
        cx.UsersMember.AsNoTracking().Where(x =>
            !x.IsDeleted && cx.UserAttribute.Any(a => a.UserId == x.Id && a.AttributeId == linkId));

    private GizmoUserProfile ToProfile(GizmoDbContext cx, UserMember user, int linkId)
    {
        var attributes = (from ua in cx.UserAttribute.AsNoTracking()
            join a in cx.Attributes.AsNoTracking() on ua.AttributeId equals a.Id
            where ua.UserId == user.Id
            select new { ua.AttributeId, a.Name, ua.Value }).ToList();

        if (!user.IsDisabled && ModuleSettings.BanTracker.Contains(user.Id))
        {
            // Operator re-enabled the user in Gizmo; clear stale SCIM ban marker without failing read requests.
            try
            {
                ModuleSettings.BanTracker.Mark(user.Id, false);
            }
            catch (Exception exception)
            {
                _service.LogAddError($"[SCIM] Failed to clear stale ban marker for user {user.Id}.", exception,
                    LogCategories.Generic);
            }
        }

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
            IsDisabledByScim = user.IsDisabled && user.EnableDate is null && ModuleSettings.BanTracker.Contains(user.Id),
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
            _service.LogAdd($"[SCIM] Created Gizmo user attribute '{name}'.", LogCategories.Generic,
                EventTypes.Information);
            _attributeIds[name] = attribute.Id;
            return attribute.Id;
        }
    }

    private int? TryFindAttributeId(string name)
    {
        using var cx = _service.GetDbNonProxyContext();
        return cx.Attributes.AsNoTracking()
            .Where(x => x.Name == name)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
    }
}
