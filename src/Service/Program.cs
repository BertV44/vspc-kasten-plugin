using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Http;
using Veeam.VSPC.Plugin.SDK.Alarms;
using Veeam.VSPC.Plugin.SDK.Auth;
using Veeam.VSPC.Plugin.SDK.Configuration;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Data;
using Veeam.VSPC.Plugin.SDK.Hosting;
using Veeam.VSPC.Plugin.SDK.Http;
using Veeam.VSPC.Plugin.SDK.Scheduling;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Settings;
using Veeam.VSPC.Plugin.SDK.Status;
using Veeam.VSPC.Plugin.SDK.WebUi;
using VspcKastenPlugin;
using VspcKastenPlugin.Kasten;
using VspcKastenPlugin.Notifications;

var builder = WebApplication.CreateBuilder(args);

// Registration with retry, mutual TLS on the plugin port, user identity from X-User-Uid on VSPC's
// connection only, rotating file logs and the typed VSPC clients.
builder.AddVspcPlugin();

// MVC as VSPC expects it: Newtonsoft.Json with enums as strings and nulls left out, and every error in
// the VSPC REST error body that the UI kit reads.
builder.Services.AddVspcPluginRestConventions(typeof(Program).Assembly);

// The SDK default policy also admits resellers. This plugin is for the provider's administrators only.
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(
        PluginPolicies.ProviderAdministrators,
        new AuthorizationPolicyBuilder(VspcUserAuthenticationOptions.DefaultScheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new PluginOwnerScopeRequirement())
            .RequireRole(nameof(VspcUserRole.Administrator), nameof(VspcUserRole.Operator))
            .Build());
    options.AddPolicy(
        PluginPolicies.PortalAdministrator,
        new AuthorizationPolicyBuilder(VspcUserAuthenticationOptions.DefaultScheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new PluginOwnerScopeRequirement())
            .RequireRole(nameof(VspcUserRole.Administrator))
            .Build());
});

// The clusters, kept by the SDK with the token encrypted at rest. The SDK connection routes
// (MapPluginConnections) are not mapped: they admit resellers and can reveal the token. The SDK
// configuration part for connections (AddPluginConnectionsConfigurationPart) is not registered either,
// because the archive would hold the tokens in clear text: ClusterConfigurationPart exports the clusters
// without them, and the settings go through the SDK settings part.
builder.Services.Configure<KastenOptions>(builder.Configuration.GetSection(KastenOptions.Section));
builder.Services.AddPluginConnections<KastenCluster, KastenClusterProbe>();
builder.Services.AddSingleton<ClusterTrust>();
builder.Services.AddSingleton<KastenApiClient>();
builder.Services.AddSingleton<KastenClusterTester>();
builder.Services.AddSingleton<ClusterStatusReader>();
builder.Services.AddPluginSettings<KastenSettings>();
builder.Services.AddPluginSettingsConfigurationPart<KastenSettings>();
builder.Services.AddPluginConfigurationPart<ClusterConfigurationPart>();

// Every cluster is read on a schedule into a cache; the pages and the plugin card read the cache. An
// operator changes the schedule under VspcPlugin:Jobs:ClusterStatusJob.
builder.Services.AddSingleton<ClusterStatusCache>();
builder.Services.AddPluginJob<ClusterStatusJob>(ClusterStatusJob.Interval, ClusterStatusJob.InitialDelay);
builder.Services.AddSingleton<IPluginStatusSource, KastenStatusSource>();

// The read history: one row per read in a plugin-local SQLite file (kasten-history.db), 30 days by default.
// It is outside the VSPC backup and the plugin does not need it: the reads fill it again. PluginUseDb stays false.
builder.Services.AddVspcPluginSqliteDb<ReadHistoryDbContext>(options => options.DatabaseFileName = ReadHistoryDbContext.FileName);
builder.Services.AddSingleton<ReadHistoryStore>();
builder.Services.AddSingleton<IClusterOverviews, ClusterOverviews>();

// The daily summary e-mail through the VSPC mail pipeline, off until a Portal Administrator turns it on. An operator
// changes the time under VspcPlugin:Jobs:SummaryEmailJob:Cron.
builder.Services.AddSingleton<SummaryEmailSender>();
builder.Services.AddPluginJob<SummaryEmailJob>(SummaryEmailJob.DefaultCron);

// Billing, off until a Portal Administrator turns it on: one charge, registered at start and when the setting is turned
// on, and one usage value per company and day from the daily job. An operator changes the time under
// VspcPlugin:Jobs:BillingUsageJob:Cron.
builder.Services.AddSingleton<CompanyDirectory>();
builder.Services.AddSingleton<KastenBilling>();
builder.Services.AddHostedService<BillingChargePublisher>();
builder.Services.AddPluginJob<BillingUsageJob>(BillingUsageJob.DefaultCron);

// One VSPC alarm per cluster, raised and resolved with its health. The SDK registers the template.
builder.Services.AddSingleton<IPluginAlarmTemplateSource, ClusterAlarmTemplates>();
builder.Services.AddSingleton<ClusterAlarms>();

// The client for the cluster APIs. A short timeout and few attempts keep a status read inside the
// 30 seconds that VSPC waits for a proxied request.
builder.Services.AddVspcPluginHttpClient(KastenApiClient.HttpClientName, options =>
{
    options.Timeout = TimeSpan.FromSeconds(10);
    options.MaxAttempts = 2;
    options.MaxConcurrentRequests = 8;
});

// Registered after the SDK client, so these actions run after the SDK built its handler: no redirect is
// followed, the server certificate is checked against the CA of the cluster (ClusterTrust), and only a GET
// on a listed path leaves the process.
builder.Services.Configure<HttpClientFactoryOptions>(KastenApiClient.HttpClientName, factory =>
    factory.HttpMessageHandlerBuilderActions.Add(handlers =>
    {
        if (handlers.PrimaryHandler is not SocketsHttpHandler primary)
        {
            throw new InvalidOperationException("The SDK HTTP client no longer uses SocketsHttpHandler.");
        }

        var trust = handlers.Services.GetRequiredService<ClusterTrust>();
        primary.AllowAutoRedirect = false;
        primary.SslOptions.RemoteCertificateValidationCallback = trust.Validate;
        handlers.AdditionalHandlers.Add(new ReadOnlyGuardHandler());
    }));

var app = builder.Build();

// Before UseVspcPlugin, which serves /content and maps the service endpoints.
app.UseForwardedCallGuard();

// Before UseVspcPlugin: connects the logger that the error filter writes unhandled errors to.
app.UseVspcPluginRestConventions();

// Health, readiness, log download and local data purge, at the paths the generated manifest names.
app.UseVspcPlugin();

app.MapControllers().RequireAuthorization(PluginPolicies.ProviderAdministrators);

// Must stay last: the build runs the host with --export-openapi to write rest-specification/api.json.
app.RunVspcPlugin(args);

public partial class Program;
