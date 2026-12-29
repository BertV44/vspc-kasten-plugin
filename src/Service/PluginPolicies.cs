namespace VspcKastenPlugin;

public static class PluginPolicies
{
    /// <summary>Portal Administrator and Portal Operator. Resellers, read-only roles and companies get 403.</summary>
    public const string ProviderAdministrators = "ProviderAdministrators";

    /// <summary>Portal Administrator only: adding, changing and removing clusters in the plugin.</summary>
    public const string PortalAdministrator = "PortalAdministrator";
}
