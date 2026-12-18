# Cyberzone.Gizmo.Scim

SCIM 2.0 endpoint inside the Gizmo server. Authentik (SCIM provider) pushes club customers into Gizmo;
Gizmo never calls Authentik.

## Layout

| Path                                    | Target         | What                                                                                                 |
|-----------------------------------------|----------------|------------------------------------------------------------------------------------------------------|
| `src/Cyberzone.Gizmo.Scim.Core`         | net6.0;net10.0 | Version-independent SCIM logic: parsing, filter, PATCH, username normalization, sync rules           |
| `src/Cyberzone.Gizmo.Scim.V2`           | net6.0         | Gizmo v2 plugin: `ScimModulePlugin`, controllers, `GizmoV2UserStore` (Core sources are compiled in)  |
| `src/Cyberzone.Gizmo.Scim.V3`           | net10.0        | Gizmo v3 plugin: `ScimIntegration`, controllers, `GizmoV3UserStore` (Core sources are compiled in)   |
| `tests/Cyberzone.Gizmo.Scim.Core.Tests` | net8.0;net10.0 | xUnit tests for Core                                                                                 |

Gizmo assemblies are not committed. The V2 and V3 projects reference them from local server folders.

## Build

1. Copy `Directory.Build.props.user.example` to `Directory.Build.props.user` and set `GizmoV2Dir` and `GizmoV3Dir`
   to the folders that contain `GizmoService.dll` of the v2 server and of the v3 server (the `app` folder of the image).
2. `dotnet build -c Release` (the solution is `Cyberzone.Gizmo.Scim.slnx`, needs .NET SDK 10 for the V3 project).
   To build only one plugin when you do not have both server installs:
   - `dotnet build src/Cyberzone.Gizmo.Scim.V3/Cyberzone.Gizmo.Scim.V3.csproj -c Release -p:GizmoV3Dir=<path>`
   - `dotnet build src/Cyberzone.Gizmo.Scim.V2/Cyberzone.Gizmo.Scim.V2.csproj -c Release -p:GizmoV2Dir=<path>`
3. `dotnet test`

## Deploy (Gizmo v2)

The module is a regular Gizmo service plugin (`IGizmoServiceModulePlugin`). On start it adds its
controllers to the server's own MVC, so SCIM is served on the web portal port and certificate.

1. Copy `Cyberzone.Gizmo.Scim.V2.dll` into `<Gizmo Server>\plugins\`.
2. Next to it, copy `Cyberzone.Gizmo.Scim.V2.example.json` to `Cyberzone.Gizmo.Scim.V2.json`
   and set a long random `BearerToken`.
3. Restart the Gizmo service. The plugin appears in Manager (enabled, scope Global by default).
4. In Manager set the plugin scope to **Server only** (otherwise clients and Manager download it too).
   The server keeps it loaded, no extra restart is needed.
5. Check `GET https://<gizmo>:<port>/scim/v2/ServiceProviderConfig` with `Authorization: Bearer <token>`.
   The server log has `[SCIM] Endpoint registered at /scim/v2, version ...` on start.

Disabling the plugin in Manager removes the endpoint after the next service restart.
The settings file is re-read when it changes, no restart needed.

The same settings are used by V3, where they are edited in the integration (see below).

| Key                    | Default       | Meaning                                                                                              |
|------------------------|---------------|------------------------------------------------------------------------------------------------------|
| `BearerToken`          |               | Token Authentik sends. Empty token = endpoint returns 503                                            |
| `LinkAttributeName`    | `AuthentikId` | Gizmo user attribute that stores SCIM `externalId` (Authentik user uid). Created if missing          |
| `AllowedAttributes`    | `[]`          | Gizmo attribute names Authentik may write via the extension schema. Others are ignored               |
| `GroupMappings`        | `[]`          | Ordered Authentik→Gizmo user group rules (`NameOrUuid=IdOrName` or `GroupName`). Empty = off         |
| `PublicBaseUrl`        | `""`          | External URL of `/scim/v2` behind the proxy, used in `meta.location`. Empty = taken from the request |
| `RejectDuplicateEmail` | `false`       | `true`: 409 when the email belongs to another user. `false`: user is saved without email             |
| `DeleteMode`           | `Disable`     | What `DELETE` does: `Disable`, or `Delete` (Gizmo soft delete, also removes the profile folder)      |
| `ActiveSyncMode`       | `OnlyScim`    | How SCIM `active` maps to Gizmo bans: `OnlyScim` (keeps operator bans), `Full`, or `Ignore`          |
| `SetRandomPassword`    | `true`        | Give synced users without a password a random one. `false`: they can log in with any password        |

Example `Cyberzone.Gizmo.Scim.V2.json`:

```json
{
  "BearerToken": "change-me-to-a-long-random-string",
  "LinkAttributeName": "AuthentikId",
  "AllowedAttributes": ["JuliaId", "DiscordId"],
  "GroupMappings": [
    "Staff=2",
    "7b9a1f20-4c3e-4b8d-9a12-0f1e2d3c4b5a=5",
    "VIP=VIP Customers",
    "Gold"
  ],
  "PublicBaseUrl": "https://gizmo.example.com/scim/v2",
  "RejectDuplicateEmail": false,
  "DeleteMode": "Disable",
  "ActiveSyncMode": "OnlyScim",
  "SetRandomPassword": true
}
```

## Deploy (Gizmo v3)

Gizmo v3 loads plugins natively: each plugin lives in its own folder under `plugins/`, and its controllers marked
`[ModuleController]` are served by the server's MVC. Settings are not a file: they belong to an integration
of type **Cyberzone SCIM**, which the server stores in the database and shows as a form.

1. Copy `Cyberzone.Gizmo.Scim.V3.dll` into `plugins/cyberzone-scim/`. The folder must contain only this DLL
   (the server skips folders with more than one). In the container the server uses `<mount>/plugins` when it exists
   (`/app/mount`, or the `MOUNT_POINT` variable; the log shows "Current mount point path"), otherwise `/app/plugins`.
2. The server adds the plugin to the plugin list, disabled. Enable it, set the scope to **Server only**, restart.
3. Create an integration of type **Cyberzone SCIM** (`POST /api/v3/integrations` with the type GUID
   `95392385-506d-443f-8366-07e3fba15b86`, or the manager UI) and fill in `BearerToken`. `AllowedAttributes` and
   `GroupMappings` are comma/semicolon-separated strings here (e.g. `Staff=2; <authentik-uuid>=5; VIP=VIP Customers; Gold`).
   Restart once more: integrations are read on start. Later changes to its settings apply without a restart.
   Create only one integration of this type.
4. Check `GET https://<gizmo>/scim/v2/ServiceProviderConfig` with `Authorization: Bearer <token>`.
   The log has `[SCIM] Endpoint registered at /scim/v2, version ...`. Without an integration the endpoint answers 503.

Example `ConfigJson` stored in the **Cyberzone SCIM** integration (same fields as in the manager UI form):

```json
{
  "BearerToken": "change-me-to-a-long-random-string",
  "LinkAttributeName": "AuthentikId",
  "AllowedAttributes": "JuliaId, DiscordId",
  "GroupMappings": "Staff=2; 7b9a1f20-4c3e-4b8d-9a12-0f1e2d3c4b5a=5; VIP=VIP Customers; Gold",
  "PublicBaseUrl": "https://gizmo.example.com/scim/v2",
  "RejectDuplicateEmail": false,
  "DeleteMode": "Disable",
  "ActiveSyncMode": "OnlyScim",
  "SetRandomPassword": true
}
```

Example `POST /api/v3/integrations` payload:

```json
{
  "name": "Authentik SCIM",
  "typeGuid": "95392385-506d-443f-8366-07e3fba15b86",
  "configJson": "{\"BearerToken\":\"change-me-to-a-long-random-string\",\"LinkAttributeName\":\"AuthentikId\",\"AllowedAttributes\":\"JuliaId, DiscordId\",\"GroupMappings\":\"Staff=2; VIP=VIP Customers; Gold\",\"PublicBaseUrl\":\"https://gizmo.example.com/scim/v2\",\"RejectDuplicateEmail\":false,\"DeleteMode\":\"Disable\",\"ActiveSyncMode\":\"OnlyScim\",\"SetRandomPassword\":true}"
}
```

Differences from v2:

- Deactivation (`active: false`, `DeleteMode: Disable`) is a v3 ban with the note "Deactivated in Authentik (SCIM)",
  visible in the user's ban history; activation is an unban. In `ActiveSyncMode: OnlyScim` (default), v3 checks the
  latest `UserDisableEntries` row so bans created by club operators or external services (such as booking) are never
  removed by SCIM.
- Users without a password can log in to v3 only with an empty password (v2 accepted any), so `SetRandomPassword`
  still matters.
- The database can be PostgreSQL; name lookups are case-insensitive in both databases.
- Group memberships are persisted in `<mount>/plugins-data/<integration PublicId>/scim-groups.json`, so they survive
  container upgrades as long as `/app/mount` (or `MOUNT_POINT`) is persistent.
- Disabling or deleting the integration in Manager does not clear the in-memory token until the next server restart.
  To disable the endpoint immediately without a restart, clear `BearerToken` and save the integration config (returns 503).

## Authentik

1. Create a SCIM provider: URL `https://<public host>/scim/v2`, token = `BearerToken`.
2. Bind it to an application and restrict users (e.g. a group of club customers). Leave group sync enabled if you
   want Authentik groups to assign Gizmo user groups via `GroupMappings` (otherwise groups are stored and ignored).
3. Reverse proxy: forward only `/scim/v2/*` to the Gizmo web portal port and pass the `Authorization` header through.

Extra attributes go through a custom SCIM property mapping added to the provider, for example:

```python
return {
    "urn:cyberzone:params:scim:schemas:extension:gizmo:2.0:User": {
        "attributes": {
            "JuliaId": request.user.attributes.get("julia_id", ""),
        }
    }
}
```

Each name must be listed in `AllowedAttributes`. An allowed attribute missing from a sent extension is removed in Gizmo.

## Sync rules

- SCIM `id` = Gizmo `UserId`; link attribute = `externalId`. Only linked users are visible through SCIM,
  so existing club accounts are never matched by name or email.
- `POST /Users` with an already linked `externalId` updates that user instead of creating a duplicate.
  A deleted user with that `externalId` is restored (undeleted) first.
- New users get the default user group (`IsDefault`). When `GroupMappings` is configured, membership in pushed
  SCIM `/Groups` updates the customer's Gizmo `UserGroup` in rule priority order (first match wins; source matches
  Authentik group `displayName` or `externalId` UUID, target matches Gizmo `UserGroup.Id` or `Name`); removing all
  mapped groups moves the customer back to Gizmo's default user group (`IsDefault`). If a matched rule points to a
  Gizmo group that does not exist, a warning is logged and the user's current group is kept. Group memberships are
  stored in `plugins-data/<integration PublicId>/scim-groups.json` (v3) or `Cyberzone.Gizmo.Scim.V2.groups.json` (v2).
  When `GroupMappings` is empty, user groups are never changed after creation. After editing `GroupMappings` (or
  upgrading from an earlier version without group sync), run a sync on the Authentik SCIM provider to apply the
  rules to existing users.
- Attribute names in `LinkAttributeName` and `AllowedAttributes` cannot contain whitespace and are limited to 45
  characters (Gizmo `Attribute.Name` constraint). Target group names in `GroupMappings` are also limited to 45
  characters. Invalid settings do not prevent Gizmo from starting; SCIM requests return `500` with the validation
  error until fixed.
- `userName` is corrected to Gizmo rules: max 30 chars, no spaces or `\ / : * ? " < > |`, no trailing dot,
  no reserved Windows names. Taken names get `_2`, `_3`, ...
- Gizmo lets a customer without a password log in with any password. With `SetRandomPassword` the plugin sets
  a random password on create and on the next update of a user that has none; a password set in Gizmo is kept.
  Passwords are never synced from Authentik.
- Synced fields: userName, name.givenName, name.familyName, primary email, mobile phone, active, allowed attributes,
  and user group (when `GroupMappings` is set). Everything else (balance, notes, address, ...) is left as is.
- `ActiveSyncMode` controls how SCIM `active` affects Gizmo bans on `POST`/`PUT`/`PATCH`:
  - `OnlyScim` (default): `active: false` bans an active user; `active: true` unbans only a ban created by SCIM
    (operator/external bans are kept intact, and `GET /Users` reports `active: true` for operator-banned users so
    Authentik does not repeatedly try to unban them).
  - `Full`: `active` mirrors Gizmo `IsDisabled` directly (`active: true` unbans any ban).
  - `Ignore`: SCIM user sync (`POST`/`PUT`/`PATCH`) never touches ban status (note: `DELETE` with `DeleteMode: Disable`
    still disables the user, and a later `POST` will not re-enable them automatically in `Ignore` mode).
- `DELETE /Users/{id}` disables the user (`DeleteMode: Disable`) or soft-deletes it (`DeleteMode: Delete`).
  Gizmo removes the profile folder of a deleted user from disk, and undelete does not bring it back.
  Authentik also sends `DELETE` when a user just leaves the provider's scope, so a scope mistake deletes many users.
- Writes go through the same `Service` methods as the operator console (`UserCreate`, `UserUpdate`, `UserDisable`, ...),
  so server events and profile folder moves happen as usual. In v3 disabling uses ban/unban and group changes use
  `UserGroupSetAsync` of `IUsersService`.

## Endpoints & troubleshooting

Exposed SCIM 2.0 routes (all require `Authorization: Bearer <BearerToken>`):

- `GET /scim/v2/ServiceProviderConfig`, `GET /scim/v2/ResourceTypes`, `GET /scim/v2/Schemas`
- `GET/POST /scim/v2/Users`, `GET/PUT/PATCH/DELETE /scim/v2/Users/{id}`
- `GET/POST /scim/v2/Groups`, `GET/PUT/PATCH/DELETE /scim/v2/Groups/{id}`

Common status codes:

- `401` — missing or invalid `BearerToken`
- `409` — duplicate email when `RejectDuplicateEmail` is `true`
- `503` — `BearerToken` is empty or the v3 integration has not been created yet (or server was not restarted after creating it)
- `500` — invalid plugin settings (detail message explains which key failed) or Gizmo database error

All plugin messages are prefixed with `[SCIM]` in the Gizmo server log and the Manager event log.

## License

Apache License 2.0 (see [LICENSE](LICENSE) and [NOTICE](NOTICE)).
