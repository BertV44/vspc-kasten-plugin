using Veeam.VSPC.Plugin.SDK.Vspc;

namespace VspcKastenPlugin.Kasten;

/// <summary>A VSPC company: its uid and its name, nothing else leaves the service.</summary>
public sealed record CompanyRef(Guid Uid, string Name);

/// <summary>The companies VSPC returned, and whether that was all of them.</summary>
/// <param name="Truncated">True when the read reached its budget: a company that is not in the list may still exist.</param>
public sealed record CompanyList(IReadOnlyList<CompanyRef> Items, bool Truncated)
{
    public CompanyRef? Find(Guid uid) => Items.FirstOrDefault(company => company.Uid == uid);
}

/// <summary>
/// The VSPC companies, read through the SDK facade <see cref="IVspcCompanies"/> with the plugin API key, never from the
/// browser. The list is kept for a few minutes: the cluster grid and the details panel resolve company names from it.
/// A company that is not in the kept list is looked for again in VSPC, so a company created a moment ago can be linked.
/// A failed read is an answer of null, not an error: the pages then show the uid instead of the name.
/// </summary>
public sealed class CompanyDirectory(IVspcCompanies companies, TimeProvider time, ILogger<CompanyDirectory> logger)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    // A listing that does not contain the company is re-read at most this often.
    private static readonly TimeSpan MinimumRefresh = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private CompanyList? _list;
    private DateTimeOffset _readAt;

    /// <summary>The companies, from the kept list while it is recent. Null when VSPC did not answer and nothing is kept.</summary>
    public async Task<CompanyList?> ListAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_list is not null && time.GetUtcNow() - _readAt < CacheFor)
            {
                return _list;
            }

            return await ReadAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The companies, with one more read from VSPC when <paramref name="uid"/> is not in the kept list. Null when VSPC
    /// did not answer.
    /// </summary>
    public async Task<CompanyList?> ListContainingAsync(Guid uid, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            var recent = _list is not null && now - _readAt < CacheFor;
            if (recent && _list!.Find(uid) is not null)
            {
                return _list;
            }

            if (recent && now - _readAt < MinimumRefresh)
            {
                return _list;
            }

            return await ReadAsync(ct) ?? _list;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops the kept list, so that the next call reads VSPC again (the tests use it).</summary>
    internal void Invalidate() => _list = null;

    private async Task<CompanyList?> ReadAsync(CancellationToken ct)
    {
        try
        {
            var page = await companies.ListAsync(ct: ct);
            _list = new CompanyList(
                [.. page.Items
                    .Where(company => company.InstanceUid != Guid.Empty)
                    .Select(company => new CompanyRef(company.InstanceUid, company.Name ?? company.InstanceUid.ToString()))
                    .OrderBy(company => company.Name, StringComparer.OrdinalIgnoreCase)],
                page.Truncated);
            _readAt = time.GetUtcNow();
            return _list;
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not read the VSPC companies");
            return null;
        }
    }

    /// <summary>The company of a cluster as the pages show it, from a list that may be missing.</summary>
    public static (string? Name, bool Unknown) Describe(Guid? uid, CompanyList? list)
    {
        if (uid is null || list is null)
        {
            return (null, false);
        }

        return list.Find(uid.Value) is { } company ? (company.Name, false) : (null, !list.Truncated);
    }
}
