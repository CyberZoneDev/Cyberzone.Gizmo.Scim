using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Cyberzone.Gizmo.Scim.V3.Infrastructure;
using Gizmo.Extensibility.Abstractions;
using Gizmo.Web.Api.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ServerService;

namespace Cyberzone.Gizmo.Scim.V3;

/// <summary>
/// Integration type of the plugin. Creating an integration of this type in Gizmo gives the module its settings
/// (<see cref="ScimIntegrationOptions"/>); the SCIM controllers are served by the server's own MVC either way.
/// Only one integration of this type is supported: its options are registered unkeyed.
/// </summary>
[ModuleMetadata("Cyberzone SCIM", "95392385-506D-443F-8366-07E3FBA15B86")]
[Name("Cyberzone SCIM")]
[ExtendedDescription("SCIM 2.0 endpoint at /scim/v2. Authentik pushes customers into Gizmo.")]
[ModuleOptions(typeof(ScimIntegrationOptions))]
public sealed class ScimIntegration : IModuleStart
{
    private readonly ModuleContext _context;
    private readonly IOptionsMonitor<ScimIntegrationOptions> _options;
    private readonly Service _service;
    private readonly ILogger<ScimIntegration> _logger;

    public ScimIntegration(ModuleContext context, IOptionsMonitor<ScimIntegrationOptions> options, Service service,
        ILogger<ScimIntegration> logger)
    {
        _context = context;
        _options = options;
        _service = service;
        _logger = logger;
        ScimGroupStoreProvider.Configure(_context.DataDirectory);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        var assembly = typeof(ScimIntegration).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString();
        bool configured;
        try
        {
            var settings = _options.CurrentValue.ToSettings();
            configured = !string.IsNullOrWhiteSpace(settings.BearerToken);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception,
                "[SCIM] Integration '{Name}' has invalid settings; requests will return 500 until fixed.",
                _context.ModuleId);
            _service.LogAddError($"[SCIM] Integration '{_context.ModuleId}' has invalid settings.", exception,
                LogCategory.Configuration);
            return Task.CompletedTask;
        }

        _logger.LogInformation("[SCIM] Endpoint registered at /scim/v2, version {Version}, integration '{Name}', token set: {Configured}",
            version, _context.ModuleId, configured);
        _service.LogAdd($"[SCIM] Endpoint registered at /scim/v2, version {version}", LogCategory.Configuration,
            LogMessageType.Information);
        return Task.CompletedTask;
    }
}
