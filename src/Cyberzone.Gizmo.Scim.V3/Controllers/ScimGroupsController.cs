using System.Text.Json;
using System.Text.Json.Nodes;
using Cyberzone.Gizmo.Scim.Core.Scim;
using Cyberzone.Gizmo.Scim.Core.Sync;
using Cyberzone.Gizmo.Scim.V3.Infrastructure;
using Gizmo.Extensibility.Abstractions;
using Gizmo.Server.Services.Repositories;
using Gizmo.Web.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ServerService;

namespace Cyberzone.Gizmo.Scim.V3.Controllers;

/// <summary>
/// SCIM /Groups endpoint. Persists pushed groups and maps member users to Gizmo UserGroups
/// according to <see cref="ScimIntegrationOptions.GroupMappings"/>.
/// </summary>
[ModuleController]
[AllowAnonymous]
[ScimAuthorize]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("/scim/v2/Groups")]
public sealed class ScimGroupsController : ControllerBase
{
    private readonly Service _service;
    private readonly IUsersService _usersService;

    public ScimGroupsController(Service service, IUsersService usersService)
    {
        _service = service;
        _usersService = usersService;
    }

    [HttpGet("")]
    public IActionResult List([FromQuery] string? filter, [FromQuery] int? startIndex, [FromQuery] int? count) =>
        Execute((groups, baseUrl) => groups.List(filter, startIndex, count, baseUrl));

    [HttpGet("{id}")]
    public IActionResult Get(string id) => Execute((groups, baseUrl) => groups.Get(id, baseUrl));

    [HttpPost("")]
    public async Task<IActionResult> Create() =>
        await ExecuteWithBody((groups, body, baseUrl) => groups.Create(body, baseUrl));

    [HttpPut("{id}")]
    public async Task<IActionResult> Replace(string id) =>
        await ExecuteWithBody((groups, body, baseUrl) => groups.Replace(id, body, baseUrl));

    [HttpPatch("{id}")]
    public async Task<IActionResult> Patch(string id) =>
        await ExecuteWithBody((groups, body, baseUrl) => groups.Patch(id, body, baseUrl));

    [HttpDelete("{id}")]
    public IActionResult Delete(string id) => Execute((groups, _) => groups.Delete(id));

    private IActionResult Execute(Func<ScimGroupService, string, ScimResponse> action)
    {
        try
        {
            var settings = ScimRequest.Settings(HttpContext);
            var users = new GizmoV3UserStore(_service, _usersService, settings);
            var groups = new ScimGroupService(users, ScimGroupStoreProvider.Current, settings, Log);
            return ScimActionResult.From(action(groups, ScimRequest.BaseUrl(HttpContext, settings)));
        }
        catch (Exception exception)
        {
            _service.LogAddError("[SCIM] Request failed: " + Request.Method + " " + Request.Path, exception,
                LogCategory.Generic);
            return ScimActionResult.From(ScimResponse.Error(500, null, exception.Message));
        }
    }

    private async Task<IActionResult> ExecuteWithBody(Func<ScimGroupService, JsonObject, string, ScimResponse> action)
    {
        JsonObject body;
        try
        {
            body = await ScimRequest.ReadBodyAsync(Request);
        }
        catch (JsonException exception)
        {
            return ScimActionResult.From(ScimResponse.Error(400, "invalidSyntax", exception.Message));
        }

        return Execute((groups, baseUrl) => action(groups, body, baseUrl));
    }

    private void Log(string message) =>
        _service.LogAdd("[SCIM] " + message, LogCategory.Generic, LogMessageType.Information);
}
