namespace VspcKastenPlugin.Kasten;

/// <summary>
/// Last check before a request leaves for a cluster: only a GET on a listed path goes out. Anything else
/// is a bug in the plugin, so it throws instead of sending.
/// </summary>
public sealed class ReadOnlyGuardHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is null || !KastenPaths.IsAllowed(request.Method, request.RequestUri))
        {
            throw new InvalidOperationException(
                $"Refused a {request.Method} request outside the read-only list of Kasten paths.");
        }

        return base.SendAsync(request, cancellationToken);
    }
}
