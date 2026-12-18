using System.Text;
using Cyberzone.Gizmo.Scim.Core.Scim;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Cyberzone.Gizmo.Scim.V2.Infrastructure;

/// <summary>
/// Writes SCIM JSON directly, bypassing Gizmo's MVC formatters (MessagePack, response wrapper)
/// and setting the RFC 7644 Location header on 201 Created responses.
/// </summary>
internal sealed class ScimActionResult : IActionResult
{
    private readonly ScimResponse _response;

    private ScimActionResult(ScimResponse response) => _response = response;

    public static IActionResult From(ScimResponse response) => new ScimActionResult(response);

    public async Task ExecuteResultAsync(ActionContext context)
    {
        var httpResponse = context.HttpContext.Response;
        httpResponse.StatusCode = _response.Status;

        if (!string.IsNullOrEmpty(_response.Location))
        {
            httpResponse.Headers.Location = _response.Location;
        }

        if (_response.Body is null)
        {
            return;
        }

        httpResponse.ContentType = ScimConstants.MediaType + "; charset=utf-8";
        await httpResponse.WriteAsync(_response.Body.ToJsonString(), Encoding.UTF8,
            context.HttpContext.RequestAborted);
    }
}
