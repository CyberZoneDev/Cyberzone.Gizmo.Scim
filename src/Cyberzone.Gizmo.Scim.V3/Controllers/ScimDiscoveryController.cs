using Cyberzone.Gizmo.Scim.Core.Scim;
using Cyberzone.Gizmo.Scim.V3.Infrastructure;
using Gizmo.Extensibility.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Cyberzone.Gizmo.Scim.V3.Controllers;

// A leading "/" keeps the route absolute: Gizmo prefixes module controllers with modules/<plugin name>.
[ModuleController]
[AllowAnonymous]
[ScimAuthorize]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("/scim/v2")]
public sealed class ScimDiscoveryController : ControllerBase
{
    [HttpGet("ServiceProviderConfig")]
    public IActionResult ServiceProviderConfig() =>
        ScimActionResult.From(new ScimResponse(200, ScimDiscovery.ServiceProviderConfig(BaseUrl)));

    [HttpGet("ResourceTypes")]
    public IActionResult ResourceTypes() =>
        ScimActionResult.From(new ScimResponse(200, ScimDiscovery.ResourceTypes(BaseUrl)));

    [HttpGet("Schemas")]
    public IActionResult Schemas() => ScimActionResult.From(new ScimResponse(200, ScimDiscovery.Schemas()));

    private string BaseUrl => ScimRequest.BaseUrl(HttpContext, ScimRequest.Settings(HttpContext));
}
