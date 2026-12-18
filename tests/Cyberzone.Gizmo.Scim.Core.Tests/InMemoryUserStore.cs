using Cyberzone.Gizmo.Scim.Core.Sync;

namespace Cyberzone.Gizmo.Scim.Core.Tests;

/// <summary>Fake Gizmo store. Unmanaged users have no ExternalId.</summary>
internal sealed class InMemoryUserStore : IGizmoUserStore
{
    private int _nextId = 1;

    public List<GizmoUserProfile> Users { get; } = new();

    public HashSet<int> Deleted { get; } = new();

    public Dictionary<int, string> Passwords { get; } = new();

    public Dictionary<int, string> UserGroups { get; } = new() { [1] = "Default" };

    public int DefaultUserGroupId { get; set; } = 1;

    public int UpdateCalls { get; private set; }

    public int SetUserGroupCalls { get; private set; }

    public int SetDisabledCalls { get; private set; }

    public Action<int, int>? OnSetUserGroup { get; set; }

    public int AddUserGroup(string name)
    {
        var id = UserGroups.Count == 0 ? 1 : UserGroups.Keys.Max() + 1;
        UserGroups[id] = name;
        return id;
    }

    public GizmoUserProfile AddUnmanaged(string username, string? email = null)
    {
        var user = new GizmoUserProfile { Id = _nextId++, Username = username, Email = email };
        Users.Add(user);
        return user;
    }

    public GizmoUserProfile? FindManagedById(int id) =>
        Copy(Managed.SingleOrDefault(x => x.Id == id));

    public GizmoUserProfile? FindManagedByExternalId(string externalId) =>
        Copy(Managed.SingleOrDefault(x => x.ExternalId == externalId));

    public int? FindDeletedIdByExternalId(string externalId) =>
        Users.Where(x => Deleted.Contains(x.Id) && x.ExternalId == externalId).Select(x => (int?)x.Id).LastOrDefault();

    public GizmoUserProfile? FindManagedByUsername(string username) =>
        Copy(Managed.SingleOrDefault(x => string.Equals(x.Username, username, StringComparison.OrdinalIgnoreCase)));

    public IReadOnlyList<GizmoUserProfile> ListManaged(int skip, int take, out int total)
    {
        var managed = Managed.OrderBy(x => x.Id).ToList();
        total = managed.Count;
        return managed.Skip(skip).Take(take).Select(x => Copy(x)!).ToList();
    }

    public bool IsUsernameTaken(string username, int? exceptUserId) =>
        Users.Any(x => x.Id != exceptUserId && string.Equals(x.Username, username, StringComparison.OrdinalIgnoreCase));

    public bool IsEmailTaken(string email, int? exceptUserId) =>
        Users.Any(x => x.Id != exceptUserId && string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase));

    public int Create(GizmoUserProfile profile)
    {
        var user = Copy(profile)!;
        user.Id = _nextId++;
        user.UserGroupId = DefaultUserGroupId;
        Users.Add(user);
        return user.Id;
    }

    public void UpdateProfile(GizmoUserProfile profile)
    {
        UpdateCalls++;
        var user = Users.Single(x => x.Id == profile.Id);
        user.Username = profile.Username;
        user.Email = profile.Email;
        user.FirstName = profile.FirstName;
        user.LastName = profile.LastName;
        user.MobilePhone = profile.MobilePhone;
    }

    public void SetDisabled(int id, bool disabled)
    {
        SetDisabledCalls++;
        var user = Users.Single(x => x.Id == id);
        user.IsDisabled = disabled;
        user.IsDisabledByScim = disabled;
    }

    public void BanByOperator(int id)
    {
        var user = Users.Single(x => x.Id == id);
        user.IsDisabled = true;
        user.IsDisabledByScim = false;
    }

    public bool HasPassword(int id) => Passwords.ContainsKey(id);

    public void SetPassword(int id, string password) => Passwords[id] = password;

    public void Delete(int id) => Deleted.Add(id);

    public void Undelete(int id) => Deleted.Remove(id);

    public void SetAttributes(int id, IReadOnlyDictionary<string, string?> attributes)
    {
        var user = Users.Single(x => x.Id == id);
        foreach (var pair in attributes)
        {
            if (pair.Value is null)
            {
                user.Attributes.Remove(pair.Key);
            }
            else
            {
                user.Attributes[pair.Key] = pair.Value;
            }
        }
    }

    public bool UserGroupExists(int id) => UserGroups.ContainsKey(id);

    public int? FindUserGroupIdByName(string name) =>
        UserGroups.Where(x => string.Equals(x.Value, name, StringComparison.OrdinalIgnoreCase))
            .Select(x => (int?)x.Key)
            .FirstOrDefault();

    public int GetDefaultUserGroupId() => DefaultUserGroupId;

    public void SetUserGroup(int id, int userGroupId)
    {
        OnSetUserGroup?.Invoke(id, userGroupId);
        SetUserGroupCalls++;
        Users.Single(x => x.Id == id).UserGroupId = userGroupId;
    }

    private IEnumerable<GizmoUserProfile> Managed => Users.Where(x => x.ExternalId != null && !Deleted.Contains(x.Id));

    private static GizmoUserProfile? Copy(GizmoUserProfile? x) => x is null
        ? null
        : new GizmoUserProfile
        {
            Id = x.Id,
            ExternalId = x.ExternalId,
            Username = x.Username,
            Email = x.Email,
            FirstName = x.FirstName,
            LastName = x.LastName,
            MobilePhone = x.MobilePhone,
            IsDisabled = x.IsDisabled,
            IsDisabledByScim = x.IsDisabledByScim,
            UserGroupId = x.UserGroupId,
            Attributes = new Dictionary<string, string>(x.Attributes, StringComparer.OrdinalIgnoreCase),
        };
}
