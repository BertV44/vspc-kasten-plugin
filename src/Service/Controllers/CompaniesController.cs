using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Veeam.VSPC.Plugin.SDK.Scoping;
using VspcKastenPlugin.Kasten;
using VspcKastenPlugin.Localized;

namespace VspcKastenPlugin.Controllers;

/// <param name="Items">At most <see cref="CompaniesController.MaxCompanies"/> companies, by name.</param>
/// <param name="Truncated">True when VSPC has more companies than <paramref name="Items"/> holds.</param>
public sealed record CompanyListView(IReadOnlyList<CompanyRef> Items, bool Truncated);

/// <summary>
/// The VSPC companies a cluster can be linked to: uid and name only. The service reads them through the SDK facade with
/// the plugin API key (the browser never calls the VSPC REST API). Portal Administrator only, like the dialog that uses it.
/// </summary>
[ApiController]
[Route("api/v1/kasten/companies")]
[Authorize(Policy = PluginPolicies.PortalAdministrator)]
public sealed class CompaniesController(CompanyDirectory companies, IPluginOwnerScopeAccessor owner) : ControllerBase
{
    /// <summary>The most companies the list returns, as the UI kit template's company filter does.</summary>
    public const int MaxCompanies = 500;

    [HttpGet]
    public async Task<ActionResult<CompanyListView>> List(CancellationToken cancellationToken)
    {
        var list = await companies.ListAsync(cancellationToken);
        if (list is null)
        {
            return ApiErrors.BadGateway(Resources.CompaniesUnavailable);
        }

        var scope = owner.Require();
        var visible = list.Items.Where(company => scope.CanSee(company.Uid)).ToList();
        return new CompanyListView([.. visible.Take(MaxCompanies)], list.Truncated || visible.Count > MaxCompanies);
    }
}
