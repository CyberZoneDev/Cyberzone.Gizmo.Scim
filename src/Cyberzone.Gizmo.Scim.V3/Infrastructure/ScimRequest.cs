using System.Text.Json;
using System.Text.Json.Nodes;
using Cyberzone.Gizmo.Scim.Core.Sync;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cyberzone.Gizmo.Scim.V3.Infrastructure;

internal static class ScimRequest
{
    /// <summary>
    /// Current integration settings. Defaults (empty token) when no integration of this type exists.
    /// </summary>
    public static ScimSettings Settings(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptionsMonitor<ScimIntegrationOptions>>().CurrentValue.ToSettings();

    /// <summary>
    /// Reads the body as JSON regardless of Content-Type (application/scim+json is not a registered MVC format).
    /// </summary>
    public static async Task<JsonObject> ReadBodyAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        var text = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
        return JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Request body must be a JSON object.");
    }

    public static string BaseUrl(HttpContext context, ScimSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.PublicBaseUrl))
        {
            return settings.PublicBaseUrl!.TrimEnd('/');
        }

        var request = context.Request;
        return $"{request.Scheme}://{request.Host}{request.PathBase}/scim/v2";
    }
}
