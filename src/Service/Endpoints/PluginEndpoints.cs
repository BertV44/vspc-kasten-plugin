using System.IO.Compression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using VspcKastenPlugin.Hosting;
using VspcKastenPlugin.Security;

namespace VspcKastenPlugin.Endpoints;

public sealed record DataPaths(string Root)
{
    public string Logs => Path.Combine(Root, "logs");
}

public static class PluginEndpoints
{
    /// <summary>Endpoints VSPC calls directly on the service, as declared in the manifest.</summary>
    public static void MapHostEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/healthcheck", () => Results.Ok());
        app.MapGet("/api/v1/readiness", () => Results.Ok());
        app.MapGet("/api/v1/logs", DownloadLogsAsync);
        app.MapDelete("/api/v1/localdata", PurgeLocalData);
    }

    /// <summary>Endpoints proxied from the portal. They must be declared in the REST specification.</summary>
    public static void MapPortalEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/me", async (HttpContext context, PortalAuth auth) =>
        {
            var identity = await auth.AuthenticateAsync(context.Request.Headers, context.RequestAborted);
            if (identity == null)
            {
                return Results.Json(new { code = "NOT_AUTHENTICATED" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            return identity.IsAllowed
                ? Results.Ok(identity)
                : Results.Json(new { code = "ROLE_NOT_ALLOWED" }, statusCode: StatusCodes.Status403Forbidden);
        });
    }

    /// <summary>Serves the UI and the package content tree, without the credential files VSPC writes there.</summary>
    public static void UsePackageFiles(this WebApplication app, PluginPackage package)
    {
        app.Use(async (context, next) =>
        {
            // "~" rejects 8.3 short names (VSPC_C~1.P12) that would bypass the name check.
            if (context.Request.Path.StartsWithSegments("/content", out var rest)
                && rest.Value is { } path && (VspcTls.IsInstallCredentialFile(path) || path.Contains('~')))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next();
        });

        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".yml"] = "text/yaml";
        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = "/content",
            FileProvider = new PhysicalFileProvider(package.ContentDirectory),
            ContentTypeProvider = contentTypes,
            ServeUnknownFileTypes = true,
        });

        if (Directory.Exists(package.UiDirectory))
        {
            var ui = new PhysicalFileProvider(package.UiDirectory);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = ui });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = ui });
        }
    }

    private static async Task DownloadLogsAsync(HttpContext context, DataPaths paths, TimeProvider time)
    {
        context.Response.ContentType = "application/zip";
        context.Response.Headers.ContentDisposition = "attachment; filename=\"vspc-kasten-plugin-logs.zip\"";

        // ZipArchive writes synchronously, so the archive is built on disk first.
        await using var buffer = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
            FileShare.None, 4096, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var limit = time.GetUtcNow().UtcDateTime.AddDays(-30);
            var files = Directory.Exists(paths.Logs) ? Directory.GetFiles(paths.Logs, "*.log") : [];
            foreach (var file in files.Where(file => File.GetLastWriteTimeUtc(file) >= limit))
            {
                await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                await using var target = archive.CreateEntry(Path.GetFileName(file)).Open();
                await source.CopyToAsync(target, context.RequestAborted);
            }
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    private static IResult PurgeLocalData(DataPaths paths)
    {
        if (Directory.Exists(paths.Logs))
        {
            foreach (var file in Directory.GetFiles(paths.Logs, "*.log"))
            {
                File.Delete(file);
            }
        }

        return Results.Ok();
    }
}
