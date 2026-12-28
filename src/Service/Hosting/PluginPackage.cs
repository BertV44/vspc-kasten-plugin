using System.Security.Cryptography;
using System.Xml.Linq;
using Veeam.AC.Service.PluginManager;
using VspcKastenPlugin.Security;

namespace VspcKastenPlugin.Hosting;

/// <summary>The deployed package: its root folder and the manifest sent to the Plugin Registry.</summary>
public sealed record PluginPackage(string Root, PluginManifest Manifest)
{
    private static readonly XNamespace NuspecNamespace = "http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd";

    public string ContentDirectory => Path.Combine(Root, "content");

    public string UiDirectory => Path.Combine(ContentDirectory, "any", "any", "ui-content");

    /// <summary>
    /// Finds the package root, the first folder at or above <paramref name="startDirectory"/> that holds
    /// content/any/any/plugin.manifest.xml. The service runs from content/any/any/service.
    /// </summary>
    public static PluginPackage Load(string startDirectory)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));
        for (var level = 0; level <= 5 && directory != null; level++, directory = directory.Parent)
        {
            var manifestPath = Path.Combine(directory.FullName, "content", "any", "any", "plugin.manifest.xml");
            if (File.Exists(manifestPath))
            {
                return new PluginPackage(directory.FullName, ReadManifest(directory.FullName, manifestPath));
            }
        }

        throw new FileNotFoundException($"plugin.manifest.xml not found at or above '{startDirectory}'.");
    }

    private static PluginManifest ReadManifest(string root, string manifestPath)
    {
        var plugin = XDocument.Load(manifestPath).Element("plugin")
            ?? throw new InvalidDataException("The manifest has no <plugin> element.");
        var nuspecPath = Directory.EnumerateFiles(root, "*.nuspec").FirstOrDefault()
            ?? throw new FileNotFoundException($"No .nuspec file in '{root}'.");
        var metadata = XDocument.Load(nuspecPath).Root?.Element(NuspecNamespace + "metadata")
            ?? throw new InvalidDataException("The nuspec has no <metadata> element.");

        string Optional(string name) => plugin.Element(name)?.Value ?? string.Empty;
        string Required(string name) => Optional(name) is { Length: > 0 } value
            ? value
            : throw new InvalidDataException($"The manifest has no <{name}> value.");
        string Package(string name) => metadata.Element(NuspecNamespace + name)?.Value
            ?? throw new InvalidDataException($"The nuspec has no <{name}> value.");

        var manifest = new PluginManifest
        {
            ManifestVersion = int.Parse(plugin.Attribute("manifestVersion")?.Value ?? "1"),
            PluginId = Required("pluginId"),
            PackageId = Package("id"),
            Name = Required("pluginName"),
            Description = Package("description"),
            Version = Package("version"),
            Icon = Package("icon").Replace('\\', '/'),
            ServiceHttpPort = int.Parse(Required("serviceHttpPort")),
            ServiceExecutableName = Required("serviceExecutableName"),
            ServiceStartArguments = Optional("serviceStartArguments"),
            ServiceOsServiceName = Optional("serviceOsServiceName"),
            ServiceHosting = Enum.Parse<PluginHosting>(Required("serviceHosting"), ignoreCase: true),
            ServiceApiKeyObtainMethod = Enum.Parse<PluginApiKeyObtainMethod>(Required("serviceApiKeyObtainMethod"), ignoreCase: true),
            ServiceHealthCheckUrl = Optional("serviceHealthCheckUrl"),
            ServiceReadinessCheckUrl = Optional("serviceReadinessCheckUrl"),
            ServicePurgeDataRequestUrl = Optional("servicePurgeDataRequestUrl"),
            ServiceLogDownloadRequestUrl = Optional("serviceLogDownloadRequestUrl"),
            ServiceUseDb = bool.Parse(Required("serviceUseDb")),
        };
        manifest.Files.AddRange(EnumerateFiles(root));
        return manifest;
    }

    private static IEnumerable<PluginFile> EnumerateFiles(string root)
    {
        var content = Path.Combine(root, "content");
        foreach (var path in Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            // Files VSPC writes at install hold private keys: never reported, never hashed.
            if (VspcTls.IsInstallCredentialFile(path))
            {
                continue;
            }

            // content/<platform>/<architecture>/<purpose>/...
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var parts = relative.Split('/');
            if (parts.Length < 5 || PurposeOf(parts[3]) is not { } purpose)
            {
                continue;
            }

            var bytes = File.ReadAllBytes(path);
            yield return new PluginFile
            {
                Path = relative,
                Sha1Hash = Convert.ToBase64String(SHA1.HashData(bytes)),
                Sha256Hash = Convert.ToBase64String(SHA256.HashData(bytes)),
                Purpose = purpose,
            };
        }
    }

    private static PluginFilePurpose? PurposeOf(string folder) => folder switch
    {
        "service" => PluginFilePurpose.ServiceContent,
        "ui-script" => PluginFilePurpose.UiScript,
        "ui-content" => PluginFilePurpose.UiContent,
        "ui-layout-config" => PluginFilePurpose.UiLayoutConfig,
        "rest-specification" => PluginFilePurpose.RestSpecification,
        _ => null,
    };
}
