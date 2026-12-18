using System.Text.Json;
using System.Text.Json.Nodes;
using Cyberzone.Gizmo.Scim.Core.Scim;
using Cyberzone.Gizmo.Scim.Core.Sync;
using Cyberzone.Gizmo.Scim.V2.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ServerService;
using SharedLib;

namespace Cyberzone.Gizmo.Scim.V2.Controllers;

/// <summary>
/// SCIM /Groups endpoint. Persists pushed groups and maps member users to Gizmo UserGroups
/// according to <see cref="ScimSettings.GroupMappings"/>.
/// </summary>
[AllowAnonymous]
[ScimAuthorize]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("scim/v2/Groups")]
public sealed class ScimGroupsController : ControllerBase
{
    private readonly Service _service;

    public ScimGroupsController(Service service)
    {
        _service = service;
    }

    [HttpGet("")]
    public IActionResult List([FromQuery] string? filter, [FromQuery] int? startIndex, [FromQuery] int? count) =>
        Execute(groups => groups.List(filter, startIndex, count, BaseUrl));

    [HttpGet("{id}")]
    public IActionResult Get(string id) => Execute(groups => groups.Get(id, BaseUrl));

    [HttpPost("")]
    public async Task<IActionResult> Create() =>
        await ExecuteWithBody((groups, body) => groups.Create(body, BaseUrl));

    [HttpPut("{id}")]
    public async Task<IActionResult> Replace(string id) =>
        await ExecuteWithBody((groups, body) => groups.Replace(id, body, BaseUrl));

    [HttpPatch("{id}")]
    public async Task<IActionResult> Patch(string id) =>
        await ExecuteWithBody((groups, body) => groups.Patch(id, body, BaseUrl));

    [HttpDelete("{id}")]
    public IActionResult Delete(string id) => Execute(groups => groups.Delete(id));

    private string BaseUrl => ScimRequest.BaseUrl(HttpContext);

    private IActionResult Execute(Func<ScimGroupService, ScimResponse> action)
    {
        try
        {
            var settings = ModuleSettings.Current!;
            var users = new GizmoV2UserStore(_service, settings);
            var groups = new ScimGroupService(users, ModuleSettings.GroupStore, settings, Log);
            return ScimActionResult.From(action(groups));
        }
        catch (Exception exception)
        {
            _service.LogAddError("[SCIM] Request failed: " + Request.Method + " " + Request.Path, exception,
                LogCategories.Generic);
            return ScimActionResult.From(ScimResponse.Error(500, null, exception.Message));
        }
    }

    private async Task<IActionResult> ExecuteWithBody(Func<ScimGroupService, JsonObject, ScimResponse> action)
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

        return Execute(groups => action(groups, body));
    }

    private void Log(string message) =>
        _service.LogAdd("[SCIM] " + message, LogCategories.Generic, EventTypes.Information);
}
