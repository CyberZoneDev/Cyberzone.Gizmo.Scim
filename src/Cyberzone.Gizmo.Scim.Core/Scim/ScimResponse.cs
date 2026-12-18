using System.Globalization;
using System.Text.Json.Nodes;

namespace Cyberzone.Gizmo.Scim.Core.Scim;

/// <summary>
/// Transport-independent HTTP answer: status code plus optional SCIM JSON body.
/// </summary>
public sealed class ScimResponse
{
    public ScimResponse(int status, JsonNode? body, string? location = null)
    {
        Status = status;
        Body = body;
        Location = location ?? (status == 201 ? ExtractLocation(body) : null);
    }

    public int Status { get; }

    public JsonNode? Body { get; }

    /// <summary>
    /// Resource URI returned as the HTTP Location header on 201 Created (RFC 7644 section 3.3).
    /// </summary>
    public string? Location { get; }

    private static string? ExtractLocation(JsonNode? body) =>
        body is JsonObject obj
        && obj["meta"] is JsonObject meta
        && meta["location"] is JsonValue location
        && location.TryGetValue<string>(out var uri)
            ? uri
            : null;

    public static ScimResponse Error(int status, string? scimType, string detail)
    {
        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.ErrorSchema),
            ["status"] = status.ToString(CultureInfo.InvariantCulture),
            ["detail"] = detail,
        };

        if (!string.IsNullOrEmpty(scimType))
        {
            body["scimType"] = scimType;
        }

        return new ScimResponse(status, body);
    }

    public static ScimResponse FromException(ScimException exception) =>
        Error(exception.Status, exception.ScimType, exception.Message);

    public static ScimResponse List(IEnumerable<JsonNode> resources, int total, int startIndex)
    {
        var array = new JsonArray();
        foreach (var resource in resources)
        {
            array.Add(resource);
        }

        return new ScimResponse(200, new JsonObject
        {
            ["schemas"] = new JsonArray(ScimConstants.ListResponseSchema),
            ["totalResults"] = total,
            ["startIndex"] = startIndex,
            ["itemsPerPage"] = array.Count,
            ["Resources"] = array,
        });
    }
}
