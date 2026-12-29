using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace VspcKastenPlugin.Kasten;

public enum ReadErrorKind
{
    /// <summary>The cluster answered 401: the token is wrong, expired or revoked.</summary>
    TokenRejected,

    /// <summary>The cluster answered 403: the ServiceAccount lacks the read permission.</summary>
    Forbidden,

    /// <summary>The cluster answered 404: Kasten, its API group or the namespace is missing.</summary>
    NotFound,

    /// <summary>The server certificate is not trusted, or does not match the host name.</summary>
    CertificateUntrusted,

    /// <summary>The cluster answered with a redirect, which the plugin never follows.</summary>
    RedirectRefused,
    Unreachable,
    Timeout,
    Unexpected,
}

/// <param name="HttpStatus">The HTTP status the cluster answered, when it answered.</param>
public sealed record ReadError(ReadErrorKind Kind, int? HttpStatus = null);

public sealed class KastenReadException(ReadError error, Exception? inner = null)
    : Exception($"Kasten read failed: {error.Kind}", inner)
{
    public ReadError Error { get; } = error;
}

/// <param name="Truncated">True when the page budget ran out before the last page.</param>
public sealed record KastenList(IReadOnlyList<JsonElement> Items, bool Truncated);

/// <summary>Lists Kasten objects through the Kubernetes API, read-only, with paging.</summary>
public sealed class KastenApiClient(IHttpClientFactory clients, ClusterTrust trust, IOptions<KastenOptions> options)
{
    public const string HttpClientName = "KastenApi";

    public Task<KastenList> ListAsync(KastenCluster cluster, KastenResource resource, CancellationToken cancellationToken)
    {
        if (!cluster.IsComplete)
        {
            throw new KastenReadException(new ReadError(ReadErrorKind.TokenRejected));
        }

        trust.Register(cluster);
        return ListAsync(clients.CreateClient(HttpClientName), cluster, resource, cancellationToken);
    }

    /// <summary>
    /// Lists through a client the caller owns, and does not touch the shared trust registry: the connection
    /// test of an unsaved cluster uses its own client, so that its CA never reaches a saved cluster's reads.
    /// </summary>
    public async Task<KastenList> ListAsync(HttpClient client, KastenCluster cluster, KastenResource resource, CancellationToken cancellationToken)
    {
        if (!cluster.IsComplete)
        {
            throw new KastenReadException(new ReadError(ReadErrorKind.TokenRejected));
        }

        var settings = options.Value;
        var path = KastenPaths.ListPath(resource, cluster.KastenNamespace);
        var items = new List<JsonElement>();
        string? next = null;

        for (var page = 0; page < settings.MaxPages; page++)
        {
            var query = $"?limit={settings.PageSize}" + (next is null ? string.Empty : $"&continue={Uri.EscapeDataString(next)}");
            using var document = await GetAsync(client, cluster, new Uri(new Uri(cluster.Endpoint!), path + query), cancellationToken);
            var root = document.RootElement;
            if (root.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(list.EnumerateArray().Select(item => item.Clone()));
            }

            next = root.TryGetProperty("metadata", out var metadata)
                && metadata.TryGetProperty("continue", out var token)
                && token.ValueKind == JsonValueKind.String
                && token.GetString() is { Length: > 0 } value
                    ? value
                    : null;
            if (next is null)
            {
                return new KastenList(items, false);
            }
        }

        return new KastenList(items, true);
    }

    private static async Task<JsonDocument> GetAsync(HttpClient client, KastenCluster cluster, Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cluster.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException error) when (IsCertificateError(error))
        {
            throw new KastenReadException(new ReadError(ReadErrorKind.CertificateUntrusted), error);
        }
        catch (HttpRequestException error)
        {
            throw new KastenReadException(new ReadError(ReadErrorKind.Unreachable), error);
        }
        catch (Exception error) when (error is TimeoutException
            || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new KastenReadException(new ReadError(ReadErrorKind.Timeout), error);
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            var kind = response.StatusCode switch
            {
                HttpStatusCode.OK => (ReadErrorKind?)null,
                HttpStatusCode.Unauthorized => ReadErrorKind.TokenRejected,
                HttpStatusCode.Forbidden => ReadErrorKind.Forbidden,
                HttpStatusCode.NotFound => ReadErrorKind.NotFound,
                _ when status is >= 300 and < 400 => ReadErrorKind.RedirectRefused,
                _ => ReadErrorKind.Unexpected,
            };
            if (kind is not null)
            {
                throw new KastenReadException(new ReadError(kind.Value, status));
            }

            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
            }
            catch (JsonException error)
            {
                throw new KastenReadException(new ReadError(ReadErrorKind.Unexpected, status), error);
            }
        }
    }

    private static bool IsCertificateError(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is AuthenticationException)
            {
                return true;
            }
        }

        return false;
    }
}
