using System.Text;
using System.Text.Json;

namespace VspcKastenPlugin.Kasten;

public enum TokenState
{
    Missing,
    Valid,
    ExpiringSoon,
    Expired,
}

/// <param name="ExpiresAt">From the <c>exp</c> claim, or the save date plus the configured lifetime.</param>
/// <param name="FromClaim">False when the token has no readable <c>exp</c> claim and the date is assumed.</param>
public sealed record TokenInfo(TokenState State, DateTimeOffset? ExpiresAt, bool FromClaim);

public static class TokenExpiry
{
    /// <summary>
    /// The <c>exp</c> claim of a JWT, read without checking the signature: the date is only shown to the
    /// operator, the cluster decides whether the token is valid.
    /// </summary>
    public static DateTimeOffset? ReadExpiry(string? token)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 3 })
        {
            return null;
        }

        try
        {
            using var payload = JsonDocument.Parse(DecodeBase64Url(parts[1]));
            return payload.RootElement.ValueKind == JsonValueKind.Object
                && payload.RootElement.TryGetProperty("exp", out var exp)
                && exp.TryGetInt64(out var seconds)
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds)
                    : null;
        }
        catch (Exception error) when (error is FormatException or JsonException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static TokenInfo Describe(KastenCluster cluster, KastenOptions options, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(cluster.Token))
        {
            return new TokenInfo(TokenState.Missing, null, false);
        }

        var claim = ReadExpiry(cluster.Token);
        var expiresAt = claim ?? cluster.TokenSavedAt?.AddDays(options.TokenLifetimeDays);
        var state = expiresAt switch
        {
            null => TokenState.Valid,
            var at when at <= now => TokenState.Expired,
            var at when at <= now.AddDays(options.TokenWarningDays) => TokenState.ExpiringSoon,
            _ => TokenState.Valid,
        };
        return new TokenInfo(state, expiresAt, claim is not null);
    }

    // JWT segments are base64url without padding (seen on OpenShift 4.22).
    private static byte[] DecodeBase64Url(string segment)
    {
        var base64 = new StringBuilder(segment.Replace('-', '+').Replace('_', '/'));
        base64.Append('=', (4 - base64.Length % 4) % 4);
        return Convert.FromBase64String(base64.ToString());
    }
}
