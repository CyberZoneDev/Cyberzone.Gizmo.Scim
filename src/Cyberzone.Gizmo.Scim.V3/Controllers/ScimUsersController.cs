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

[ModuleController]
[AllowAnonymous]
[ScimAuthorize]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("/scim/v2/Users")]
public sealed class ScimUsersController : ControllerBase
{
    private readonly Service _service;
    private readonly IUsersService _usersService;

    public ScimUsersController(Service service, IUsersService usersService)
    {
        _service = service;
        _usersService = usersService;
    }

    [HttpGet("")]
    public IActionResult List([FromQuery] string? filter, [FromQuery] int? startIndex, [FromQuery] int? count) =>
        Execute((users, baseUrl) => users.List(filter, startIndex, count, baseUrl));

    [HttpGet("{id}")]
    public IActionResult Get(string id) => Execute((users, baseUrl) => users.Get(id, baseUrl));

    [HttpPost("")]
    public async Task<IActionResult> Create() =>
        await ExecuteWithBody((users, body, baseUrl) => users.Create(body, baseUrl));

    [HttpPut("{id}")]
    public async Task<IActionResult> Replace(string id) =>
        await ExecuteWithBody((users, body, baseUrl) => users.Replace(id, body, baseUrl));

    [HttpPatch("{id}")]
    public async Task<IActionResult> Patch(string id) =>
        await ExecuteWithBody((users, body, baseUrl) => users.Patch(id, body, baseUrl));

    [HttpDelete("{id}")]
    public IActionResult Delete(string id) => Execute((users, _) => users.Delete(id));

    private IActionResult Execute(Func<ScimUserService, string, ScimResponse> action)
    {
        try
        {
            var settings = ScimRequest.Settings(HttpContext);
            var store = new GizmoV3UserStore(_service, _usersService, settings);
            var users = new ScimUserService(store, settings, Log, ScimGroupStoreProvider.Current);
            return ScimActionResult.From(action(users, ScimRequest.BaseUrl(HttpContext, settings)));
        }
        catch (Exception exception)
        {
            _service.LogAddError("[SCIM] Request failed: " + Request.Method + " " + Request.Path, exception,
                LogCategory.Generic);
            return ScimActionResult.From(ScimResponse.Error(500, null, exception.Message));
        }
    }

    private async Task<IActionResult> ExecuteWithBody(Func<ScimUserService, JsonObject, string, ScimResponse> action)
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

        return Execute((users, baseUrl) => action(users, body, baseUrl));
    }

    private void Log(string message) =>
        _service.LogAdd("[SCIM] " + message, LogCategory.Generic, LogMessageType.Information);
}
