using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Auth;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Testing;
using Veeam.VSPC.Plugin.SDK.Vspc;
using Xunit;

namespace VspcKastenPlugin.Tests;

/// <summary>The real host over a throwaway content root, with no VSPC certificate: the real boundary.</summary>
public class PluginHost : PluginHostFixtureBase<Program>
{
    public PluginHost()
        : base(
            pluginId: "cd6578cd-c57d-4e27-a492-5acdd8d763bf",
            pluginName: "Kasten K10",
            packageId: "VspcKastenPlugin",
            executableName: "VspcKastenPlugin.Service.exe",
            tempDirectoryPrefix: "vspc-kasten-plugin-tests")
    {
    }
}

/// <summary>
/// A host that believes X-User-Uid without a VSPC certificate, with users and owners from the SDK fakes
/// and a REST client that never answers, because a test host cannot reach VSPC.
/// </summary>
public sealed class TrustedPluginHost : PluginHost
{
    public static readonly Guid ProviderOperator = new("55555555-5555-5555-5555-555555555555");
    public static readonly Guid ReadonlyOperator = new("44444444-4444-4444-4444-444444444444");

    public IVspcRestClient Rest { get; } = Substitute.For<IVspcRestClient>();

    protected override bool TrustUnsignedCallers => true;

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IVspcUserDirectory>();
        services.AddSingleton<IVspcUserDirectory, TestUserDirectory>();
        services.RemoveAll<IPluginOwnerDirectory>();
        services.AddSingleton<IPluginOwnerDirectory, FakeOwnerDirectory>();
        services.RemoveAll<IVspcRestClient>();
        services.AddSingleton(Rest);
    }

    private sealed class TestUserDirectory : IVspcUserDirectory
    {
        private readonly FakeVspcUserDirectory _sdkUsers = new();

        public Task<VspcUserInfo?> GetUserAsync(Guid userUid, CancellationToken ct = default)
        {
            if (userUid == ProviderOperator)
            {
                return Task.FromResult<VspcUserInfo?>(new VspcUserInfo(
                    userUid, "operator", null, VspcUserRole.Operator, PluginTestUsers.ProviderOrganization, true));
            }

            if (userUid == ReadonlyOperator)
            {
                return Task.FromResult<VspcUserInfo?>(new VspcUserInfo(
                    userUid, "readonly", null, VspcUserRole.ReadonlyOperator, PluginTestUsers.ProviderOrganization, true));
            }

            return _sdkUsers.GetUserAsync(userUid, ct);
        }

        public void Invalidate(Guid userUid)
        {
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PluginHostCollection
{
    // VSPC_PLUGIN_DATA_ROOT is process-wide, so hosts must not run in parallel.
    public const string Name = "Plugin host";
}
