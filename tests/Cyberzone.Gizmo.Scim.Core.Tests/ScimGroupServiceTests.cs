using System.Text.Json.Nodes;
using Cyberzone.Gizmo.Scim.Core.Scim;
using Cyberzone.Gizmo.Scim.Core.Sync;

namespace Cyberzone.Gizmo.Scim.Core.Tests;

public class ScimGroupServiceTests
{
    private const string BaseUrl = "https://gizmo.example/scim/v2";

    private readonly InMemoryUserStore _users = new();
    private readonly InMemoryGroupStore _groupStore = new();
    private readonly List<string> _logs = new();
    private readonly int _staffGroupId;
    private readonly int _vipGroupId;
    private readonly int _goldGroupId;

    public ScimGroupServiceTests()
    {
        _staffGroupId = _users.AddUserGroup("Admins");
        _vipGroupId = _users.AddUserGroup("VIP Customers");
        _goldGroupId = _users.AddUserGroup("Gold");
    }

    [Fact]
    public void GroupMapping_parse_supports_explicit_and_shorthand_and_rejects_invalid()
    {
        var explicitRule = GroupMapping.Parse("  Staff = Admins  ");
        Assert.Equal("Staff", explicitRule.SourceGroup);
        Assert.Equal("Admins", explicitRule.TargetGroup);

        var shorthand = GroupMapping.Parse("  Gold ");
        Assert.Equal("Gold", shorthand.SourceGroup);
        Assert.Equal("Gold", shorthand.TargetGroup);

        var withEqualsInSource = GroupMapping.Parse("cn=vip,ou=groups=5");
        Assert.Equal("cn=vip,ou=groups", withEqualsInSource.SourceGroup);
        Assert.Equal("5", withEqualsInSource.TargetGroup);

        Assert.Throws<InvalidOperationException>(() => GroupMapping.Parse(""));
        Assert.Throws<InvalidOperationException>(() => GroupMapping.Parse("=Admins"));
        Assert.Throws<InvalidOperationException>(() => GroupMapping.Parse("Staff="));
        Assert.Throws<InvalidOperationException>(() =>
            GroupMapping.Parse("Staff=" + new string('x', FieldLimits.GroupName + 1)));
    }

    [Fact]
    public void Patch_add_and_remove_members_applies_priority_and_falls_back_to_default()
    {
        var settings = new ScimSettings { GroupMappings = { "Staff=Admins", "VIP=VIP Customers", "Gold" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        Assert.Equal(_users.DefaultUserGroupId, _users.Users.Single().UserGroupId);

        var goldId = CreateGroup(groupService, "ak-g-gold", "Gold");
        var vipId = CreateGroup(groupService, "ak-g-vip", "VIP");

        // Add to Gold -> user moves to Gold.
        var addGold = Patch($$"""{"Operations":[{"op":"add","path":"members","value":[{"value":"{{userId}}"}]}]}""");
        Assert.Equal(200, groupService.Patch(goldId, addGold, BaseUrl).Status);
        Assert.Equal(_goldGroupId, _users.Users.Single().UserGroupId);

        // Also add to VIP (higher priority) -> user moves to VIP Customers.
        var addVip = Patch($$"""{"Operations":[{"op":"add","path":"members","value":[{"value":"{{userId}}"}]}]}""");
        Assert.Equal(200, groupService.Patch(vipId, addVip, BaseUrl).Status);
        Assert.Equal(_vipGroupId, _users.Users.Single().UserGroupId);

        // Remove from VIP (Authentik style: remove + value array) -> falls back to Gold.
        var removeVip = Patch($$"""{"Operations":[{"op":"remove","path":"members","value":[{"value":"{{userId}}"}]}]}""");
        Assert.Equal(200, groupService.Patch(vipId, removeVip, BaseUrl).Status);
        Assert.Equal(_goldGroupId, _users.Users.Single().UserGroupId);

        // Remove from Gold (RFC filter style: members[value eq "..."]) -> falls back to Default.
        var removeGold = Patch($$"""{"Operations":[{"op":"remove","path":"members[value eq \"{{userId}}\"]"}]}""");
        Assert.Equal(200, groupService.Patch(goldId, removeGold, BaseUrl).Status);
        Assert.Equal(_users.DefaultUserGroupId, _users.Users.Single().UserGroupId);
    }

    [Fact]
    public void Put_without_members_preserves_members_and_reconciles_when_renamed()
    {
        var settings = new ScimSettings { GroupMappings = { "VIP=VIP Customers" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        var groupId = CreateGroup(groupService, "ak-g-1", "Regular");
        groupService.Patch(groupId,
            Patch($$"""{"Operations":[{"op":"add","path":"members","value":[{"value":"{{userId}}"}]}]}"""), BaseUrl);
        Assert.Equal(_users.DefaultUserGroupId, _users.Users.Single().UserGroupId);

        // Authentik sends PUT without "members" on group rename.
        var renameToVip = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.GroupSchema),
            ["externalId"] = "ak-g-1",
            ["displayName"] = "VIP",
        };
        var response = groupService.Replace(groupId, renameToVip, BaseUrl);
        Assert.Equal(200, response.Status);
        Assert.Equal(_vipGroupId, _users.Users.Single().UserGroupId);
        Assert.Single(response.Body!["members"]!.AsArray());

        // Rename away from VIP -> member falls back to Default.
        var renameBack = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.GroupSchema),
            ["externalId"] = "ak-g-1",
            ["displayName"] = "Archived",
        };
        groupService.Replace(groupId, renameBack, BaseUrl);
        Assert.Equal(_users.DefaultUserGroupId, _users.Users.Single().UserGroupId);
    }

    [Fact]
    public void Delete_group_reconciles_former_members_to_next_group_or_default()
    {
        var settings = new ScimSettings { GroupMappings = { "Staff=Admins", "Gold" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        var staffId = CreateGroup(groupService, "ak-g-staff", "Staff", userId);
        CreateGroup(groupService, "ak-g-gold", "Gold", userId);
        Assert.Equal(_staffGroupId, _users.Users.Single().UserGroupId);

        Assert.Equal(204, groupService.Delete(staffId).Status);
        Assert.Equal(_goldGroupId, _users.Users.Single().UserGroupId);
        Assert.Equal(404, groupService.Get(staffId, BaseUrl).Status);
    }

    [Fact]
    public void Missing_target_gizmo_group_logs_warning_and_keeps_current_group()
    {
        var settings = new ScimSettings { GroupMappings = { "VIP=NonExistentGroup" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        _users.SetUserGroup(userId, _goldGroupId);
        var callsBefore = _users.SetUserGroupCalls;

        CreateGroup(groupService, "ak-g-vip", "VIP", userId);

        Assert.Equal(_goldGroupId, _users.Users.Single().UserGroupId);
        Assert.Equal(callsBefore, _users.SetUserGroupCalls);
        Assert.Contains(_logs, x => x.Contains("NonExistentGroup") && x.Contains("not found"));
    }

    [Fact]
    public void Mapping_supports_numeric_gizmo_group_id_and_authentik_external_id()
    {
        var numericNameGroupId = _users.AddUserGroup("2025");
        var settings = new ScimSettings
        {
            GroupMappings = { $"ak-g-vip={_vipGroupId}", "Promo=2025", "Broken=999" },
        };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");

        // Match by Authentik externalId -> Gizmo numeric Id (survives displayName rename).
        var vipGroupId = CreateGroup(groupService, "ak-g-vip", "Old VIP Name", userId);
        Assert.Equal(_vipGroupId, _users.Users.Single().UserGroupId);

        // Numeric target "2025" does not exist as an Id, so it falls back to group named "2025".
        var promoGroupId = CreateGroup(groupService, "ak-g-promo", "Promo", userId);
        groupService.Delete(vipGroupId);
        Assert.Equal(numericNameGroupId, _users.Users.Single().UserGroupId);

        // Missing numeric Id "999" logs warning and keeps current group.
        var callsBefore = _users.SetUserGroupCalls;
        CreateGroup(groupService, "ak-g-broken", "Broken", userId);
        groupService.Delete(promoGroupId);
        Assert.Equal(numericNameGroupId, _users.Users.Single().UserGroupId);
        Assert.Equal(callsBefore, _users.SetUserGroupCalls);
        Assert.Contains(_logs, x => x.Contains("'999'") && x.Contains("not found"));
    }

    [Fact]
    public void Empty_group_mappings_leaves_user_groups_untouched()
    {
        var settings = new ScimSettings();
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        _users.SetUserGroup(userId, _goldGroupId);
        var callsBefore = _users.SetUserGroupCalls;

        var groupId = CreateGroup(groupService, "ak-g-vip", "VIP", userId);
        Assert.Equal(200, groupService.Get(groupId, BaseUrl).Status);
        Assert.Equal(_goldGroupId, _users.Users.Single().UserGroupId);
        Assert.Equal(callsBefore, _users.SetUserGroupCalls);
    }

    [Fact]
    public void User_restore_and_update_reconcile_group_against_persisted_memberships()
    {
        var settings = new ScimSettings { DeleteMode = DeleteMode.Delete, GroupMappings = { "VIP=VIP Customers" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        CreateGroup(groupService, "ak-g-vip", "VIP", userId);
        Assert.Equal(_vipGroupId, _users.Users.Single().UserGroupId);

        // Soft-delete user, manually reset group in Gizmo, then restore via POST /Users.
        userService.Delete(userId.ToString());
        _users.SetUserGroup(userId, _users.DefaultUserGroupId);

        var restored = userService.Create(new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.UserSchema),
            ["externalId"] = "ak-1",
            ["userName"] = "john",
            ["active"] = true,
        }, BaseUrl);

        Assert.Equal(201, restored.Status);
        Assert.Equal(_vipGroupId, _users.Users.Single().UserGroupId);
    }

    [Fact]
    public void List_groups_supports_filter_and_pagination()
    {
        var settings = new ScimSettings();
        var groupService = new ScimGroupService(_users, _groupStore, settings);

        CreateGroup(groupService, "ext-1", "Alpha");
        CreateGroup(groupService, "ext-2", "Beta");
        CreateGroup(groupService, "ext-3", "Gamma");

        var filtered = groupService.List("displayName eq \"beta\"", null, null, BaseUrl);
        Assert.Equal(1, filtered.Body!["totalResults"]!.GetValue<int>());
        Assert.Equal("Beta", filtered.Body!["Resources"]![0]!["displayName"]!.GetValue<string>());

        var page = groupService.List(null, startIndex: 2, count: 1, BaseUrl);
        Assert.Equal(3, page.Body!["totalResults"]!.GetValue<int>());
        Assert.Equal(1, page.Body!["itemsPerPage"]!.GetValue<int>());
        Assert.Equal("Beta", page.Body!["Resources"]![0]!["displayName"]!.GetValue<string>());
    }

    [Fact]
    public void JsonFileGroupStore_persists_groups_across_instances()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cyberzone-scim-tests-" + Guid.NewGuid().ToString("N"));
        var filePath = Path.Combine(tempDir, "scim-groups.json");
        try
        {
            var first = new JsonFileGroupStore(filePath);
            first.Save(new ScimGroupRecord
            {
                Id = "g1",
                ExternalId = "ext-1",
                DisplayName = "VIP",
                Members = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "10", "20" },
                CreatedTime = DateTime.UtcNow,
                ModifiedTime = DateTime.UtcNow,
            });

            var reloaded = new JsonFileGroupStore(filePath);
            var loaded = reloaded.FindById("g1");
            Assert.NotNull(loaded);
            Assert.Equal("VIP", loaded!.DisplayName);
            Assert.Equal("ext-1", loaded.ExternalId);
            Assert.Contains("10", loaded.Members);
            Assert.Contains("20", loaded.Members);

            Assert.True(reloaded.Delete("g1"));
            Assert.Null(new JsonFileGroupStore(filePath).FindById("g1"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonFileGroupStore_does_not_poison_cache_on_corrupted_file()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cyberzone-scim-tests-" + Guid.NewGuid().ToString("N"));
        var filePath = Path.Combine(tempDir, "scim-groups.json");
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(filePath, "{ invalid json");

            var store = new JsonFileGroupStore(filePath);
            Assert.ThrowsAny<Exception>(() => store.ListAll());
            // Second call must still attempt to load and fail rather than silently returning an empty cache.
            Assert.ThrowsAny<Exception>(() => store.ListAll());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Patch_replace_on_filtered_member_swaps_old_member_for_new()
    {
        var settings = new ScimSettings { GroupMappings = { "VIP=VIP Customers" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var user1 = CreateUser(userService, "ak-1", "john");
        var user2 = CreateUser(userService, "ak-2", "jane");
        var vipId = CreateGroup(groupService, "ak-g-vip", "VIP", user1);

        Assert.Equal(_vipGroupId, _users.Users.Single(x => x.Id == user1).UserGroupId);
        Assert.Equal(_users.DefaultUserGroupId, _users.Users.Single(x => x.Id == user2).UserGroupId);

        var swap = Patch($$$"""{"Operations":[{"op":"replace","path":"members[value eq \"{{{user1}}}\"]","value":{"value":"{{{user2}}}"}}]}""");
        Assert.Equal(200, groupService.Patch(vipId, swap, BaseUrl).Status);

        Assert.Equal(_users.DefaultUserGroupId, _users.Users.Single(x => x.Id == user1).UserGroupId);
        Assert.Equal(_vipGroupId, _users.Users.Single(x => x.Id == user2).UserGroupId);
    }

    [Fact]
    public void Put_without_external_id_preserves_existing_external_id_without_spurious_reconcile()
    {
        var settings = new ScimSettings { GroupMappings = { "ak-g-vip=VIP Customers" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        var groupId = CreateGroup(groupService, "ak-g-vip", "VIP", userId);
        var callsBefore = _users.SetUserGroupCalls;

        // PUT with same displayName and omitted externalId/members -> no-op.
        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.GroupSchema),
            ["displayName"] = "VIP",
        };
        var response = groupService.Replace(groupId, body, BaseUrl);

        Assert.Equal(200, response.Status);
        Assert.Equal("ak-g-vip", response.Body!["externalId"]!.GetValue<string>());
        Assert.Equal(_vipGroupId, _users.Users.Single().UserGroupId);
        Assert.Equal(callsBefore, _users.SetUserGroupCalls);
    }

    [Fact]
    public void Retry_after_transient_db_error_on_patch_and_delete_still_reconciles()
    {
        var settings = new ScimSettings { GroupMappings = { "VIP=VIP Customers" } };
        var userService = new ScimUserService(_users, settings, _logs.Add, _groupStore);
        var groupService = new ScimGroupService(_users, _groupStore, settings, _logs.Add);

        var userId = CreateUser(userService, "ak-1", "john");
        var vipId = CreateGroup(groupService, "ak-g-vip", "VIP");

        // Simulate transient DB failure on PATCH add.
        _users.OnSetUserGroup = (_, _) => throw new InvalidOperationException("DB timeout");
        var addVip = Patch($$"""{"Operations":[{"op":"add","path":"members","value":[{"value":"{{userId}}"}]}]}""");
        Assert.Throws<InvalidOperationException>(() => groupService.Patch(vipId, addVip, BaseUrl));

        // Group store was not prematurely mutated; retrying succeeds and moves user to VIP.
        Assert.DoesNotContain(userId.ToString(), _groupStore.FindById(vipId)!.Members);
        _users.OnSetUserGroup = null;
        Assert.Equal(200, groupService.Patch(vipId, addVip, BaseUrl).Status);
        Assert.Equal(_vipGroupId, _users.Users.Single().UserGroupId);

        // Simulate transient DB failure on DELETE.
        _users.OnSetUserGroup = (_, _) => throw new InvalidOperationException("DB timeout");
        Assert.Throws<InvalidOperationException>(() => groupService.Delete(vipId));

        // Group still exists so retry does not 404 and rolls user back to Default.
        Assert.NotNull(_groupStore.FindById(vipId));
        _users.OnSetUserGroup = null;
        Assert.Equal(204, groupService.Delete(vipId).Status);
        Assert.Null(_groupStore.FindById(vipId));
        Assert.Equal(_users.DefaultUserGroupId, _users.Users.Single().UserGroupId);
    }

    [Fact]
    public void Create_sets_location_and_filtered_list_respects_count_and_start_index()
    {
        var settings = new ScimSettings();
        var groupService = new ScimGroupService(_users, _groupStore, settings);

        var created = groupService.Create(new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.GroupSchema),
            ["externalId"] = "ext-1",
            ["displayName"] = "Alpha",
        }, BaseUrl);

        Assert.Equal(201, created.Status);
        Assert.Equal(BaseUrl + "/Groups/" + created.Body!["id"]!.GetValue<string>(), created.Location);

        var zeroCount = groupService.List("displayName eq \"Alpha\"", startIndex: 1, count: 0, BaseUrl);
        Assert.Equal(1, zeroCount.Body!["totalResults"]!.GetValue<int>());
        Assert.Equal(0, zeroCount.Body!["itemsPerPage"]!.GetValue<int>());
        Assert.Empty(zeroCount.Body!["Resources"]!.AsArray());

        var pastEnd = groupService.List("displayName eq \"Alpha\"", startIndex: 2, count: 10, BaseUrl);
        Assert.Equal(1, pastEnd.Body!["totalResults"]!.GetValue<int>());
        Assert.Equal(2, pastEnd.Body!["startIndex"]!.GetValue<int>());
        Assert.Empty(pastEnd.Body!["Resources"]!.AsArray());
    }

    private static int CreateUser(ScimUserService service, string externalId, string username)
    {
        var response = service.Create(new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.UserSchema),
            ["externalId"] = externalId,
            ["userName"] = username,
            ["active"] = true,
        }, BaseUrl);
        Assert.Equal(201, response.Status);
        return int.Parse(response.Body!["id"]!.GetValue<string>());
    }

    private static string CreateGroup(ScimGroupService service, string externalId, string displayName,
        params int[] memberIds)
    {
        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.GroupSchema),
            ["externalId"] = externalId,
            ["displayName"] = displayName,
        };
        if (memberIds.Length > 0)
        {
            var members = new JsonArray();
            foreach (var id in memberIds)
            {
                members.Add(new JsonObject { ["value"] = id.ToString() });
            }

            body["members"] = members;
        }

        var response = service.Create(body, BaseUrl);
        Assert.Equal(201, response.Status);
        return response.Body!["id"]!.GetValue<string>();
    }

    private static JsonObject Patch(string json) => JsonNode.Parse(json)!.AsObject();
}
