namespace VspcKastenPlugin;

/// <summary>
/// Refuses with 403 a browser call that VSPC forwarded to a service endpoint or to <c>/content</c>. VSPC
/// adds <c>X-Forwarded-For</c> only to the calls it forwards from a browser. The platform asks for this
/// check; the SDK 9.4.0 service endpoints do not make it (docs/sdk-deviations.md).
/// </summary>
public static class ForwardedCallGuard
{
    private static readonly PathString[] Guarded = ["/api/v1/service", "/content"];

    public static IApplicationBuilder UseForwardedCallGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.ContainsKey("X-Forwarded-For")
                && Guarded.Any(path => context.Request.Path.StartsWithSegments(path, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        });
}
