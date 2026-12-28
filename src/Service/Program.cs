using Microsoft.AspNetCore.Authorization;
using Veeam.VSPC.Plugin.SDK.Auth;
using Veeam.VSPC.Plugin.SDK.Hosting;
using Veeam.VSPC.Plugin.SDK.Scoping;
using VspcKastenPlugin;

var builder = WebApplication.CreateBuilder(args);

// Registration with retry, mutual TLS on the plugin port, user identity from X-User-Uid on VSPC's
// connection only, rotating file logs and the typed VSPC clients.
builder.AddVspcPlugin();
builder.Services.AddControllers();

// The SDK default policy also admits resellers. This plugin is for the provider's administrators only.
builder.Services.AddAuthorization(options => options.AddPolicy(
    PluginPolicies.ProviderAdministrators,
    new AuthorizationPolicyBuilder(VspcUserAuthenticationOptions.DefaultScheme)
        .RequireAuthenticatedUser()
        .AddRequirements(new PluginOwnerScopeRequirement())
        .RequireRole(nameof(VspcUserRole.Administrator), nameof(VspcUserRole.Operator))
        .Build()));

var app = builder.Build();

// Health, readiness, log download and local data purge, at the paths the generated manifest names.
app.UseVspcPlugin();

app.MapControllers().RequireAuthorization(PluginPolicies.ProviderAdministrators);

// Must stay last: the build runs the host with --export-openapi to write rest-specification/api.json.
app.RunVspcPlugin(args);

public partial class Program;
