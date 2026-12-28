using System.Text.Json.Serialization;
using Veeam.AC.Service.PluginManager;
using VspcKastenPlugin.Endpoints;
using VspcKastenPlugin.Hosting;
using VspcKastenPlugin.Security;
using VspcKastenPlugin.Vspc;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

var dataRoot = configuration["DataDirectory"] is { Length: > 0 } configured
    ? configured
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VspcKastenPlugin");
var paths = new DataPaths(dataRoot);
builder.Logging.AddProvider(new FileLoggerProvider(paths.Logs, TimeProvider.System));
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

var package = PluginPackage.Load(configuration["PackageDirectory"] ?? AppContext.BaseDirectory);
var tls = VspcTls.Load(AppContext.BaseDirectory);
var registryAddress = configuration["GRPC_PLUGIN_REGISTRY_ADDRESS"] is { Length: > 0 } address
    ? address
    : $"http://localhost:{configuration.GetValue("GRPC_PLUGIN_REGISTRY_PORT", 5017)}";

// Loopback only: VSPC proxies portal requests from the same machine.
var port = configuration.GetValue("ListenPort", package.Manifest.ServiceHttpPort);
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");

builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(package);
builder.Services.AddSingleton(tls);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddGrpcClient<PluginRegistry.PluginRegistryClient>(options => options.Address = new Uri(registryAddress))
    .ConfigurePrimaryHttpMessageHandler(() => tls.CreateHandler());
builder.Services.AddSingleton<IVspcUsers, VspcServices>();
builder.Services.AddSingleton<PortalAuth>();
builder.Services.AddHostedService<RegistrationService>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();
app.Logger.LogInformation(
    "Starting {Version} on port {Port}, registry {Registry}, client certificate {Client}, registry certificate {Server}",
    package.Manifest.Version, port, registryAddress, tls.HasClientCertificate, tls.HasRegistryCertificate);

// Header names only, never values, to diagnose what the portal proxy forwards.
app.Use(async (context, next) =>
{
    await next();
    if (context.Request.Path.Value is { } path && path is not ("/api/v1/healthcheck" or "/api/v1/readiness"))
    {
        app.Logger.LogInformation("{Method} {Path} {Status}, user header {Uid}, token header {Token}",
            context.Request.Method, path, context.Response.StatusCode,
            context.Request.Headers.ContainsKey(PortalAuth.UserUidHeader),
            context.Request.Headers.ContainsKey(PortalAuth.AccessTokenHeader));
    }
});

app.UsePackageFiles(package);
app.MapHostEndpoints();
app.MapPortalEndpoints();
app.Run();

public partial class Program;
