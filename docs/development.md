# Development and packaging

The commands on this page were run on macOS 27.3 (arm64) with .NET SDK 10.0.405, Node.js 22.24.0 and
npm 11. The package builds on macOS, Linux or Windows (see below).

## Prerequisites

- .NET SDK 10
- Node.js 22 and npm 11 (npm 10 fails on the UI kit packages, see [SDK deviations](sdk-deviations.md))
- The VSPC 9.4 SDK: download "SDK & Plugin examples" from <https://www.veeam.com/kb4311> and extract
  the folder `Veeam.VSPC.Plugin.Template-9.4.0.37477` of the archive as `sdk-drop/extracted`, so that
  `sdk-drop/extracted/redist` and `sdk-drop/extracted/npm_packages` exist.

`sdk-drop/` is ignored by Git. `nuget.config` reads the `Veeam.*` NuGet packages from
`sdk-drop/extracted/redist`, and `src/UI/package.json` reads the UI kit from
`sdk-drop/extracted/npm_packages`. The SDK is subject to Veeam's license terms. Never commit it.

Optional: the manifest validator, which the build then runs on every build.

```bash
dotnet tool update --global Veeam.VSPC.Plugin.Tool --version 9.4.0.37477
```

```bash
vspc-plugin validate src/Service/plugin.manifest.xml
```

## Build the UI

```bash
cd src/UI
npx --yes npm@11 ci
npm run check-types
npm test
npm run build:production
```

The UI tests (`npm test`) check the locale files, the form checks of the cluster dialog and the
reading of the service's error body, and, with Testing Library in jsdom, the Clusters page (the
overview call, the actions by role, the community notice), the cluster dialog (the body sent, the
saved token kept, the token asked again, the service's reason shown) and the details panel. The API is
mocked; jsdom has no layout, so the grids draw no rows. The first run transforms the UI kit and takes
about a minute and a half. The service test `UiContractTests` checks the JSON names that
`src/UI/src/api.ts` reads.

## Test the service

```bash
dotnet test tests/Service.Tests
```

The tests start the real plugin host from the SDK testing package, without VSPC. They check the
service routes, the refusal of a forged `X-User-Uid` without VSPC's certificate, which roles get each
route (`401` without a user, `403` for refused roles, `403` for the Portal Operator on cluster changes),
that the token is never returned and is encrypted at rest, and the cluster read against a local HTTPS
server that answers like the Kubernetes API: CA check, refused redirect, timeout, paging, read-only
guard, the status job, the health rules, the plugin card, the VSPC error body and the refusal of a
forwarded call to the service endpoints. The answers are shaped after Kasten 9.0.13 ([data sources](data-sources.md)).

The read history uses a real SQLite file in the test data folder: recording by Refresh and by the job,
the retention, the deletion with the cluster, the fallback of the overview after the cache is emptied
(without any alarm call, also for the details of a cluster), the trend route, its refusals and its 503 when the
file cannot be read, the query plans of the trend, the latest read and the prune (an index, no sort in memory), a scan of the file for the token, and that
the migration matches the model. The scheduled job is turned off in the test host (it would add rows
while a test counts them). The purge is tested by running the release, file delete and restore steps of
the SDK local data owners, not through the purge endpoint, which only VSPC can call.

To change the history model, add a migration. `dotnet ef` needs the design package, which the build
adds only with `EF_DESIGN=true` (it must not travel in the plugin package):

```bash
dotnet tool install dotnet-ef --version 8.0.4 --tool-path /tmp/ef-tools
EF_DESIGN=true SkipPluginUiBuild=true /tmp/ef-tools/dotnet-ef migrations add <Name> --project src/Service/Service.csproj --context ReadHistoryDbContext --output-dir Kasten/Migrations
```

Revert the `packages.lock.json` change that this run causes. A test fails while the model has a change
that no migration covers.

`LiveClusterTests` reads a real cluster through the plugin and is skipped unless three variables are
set. Use the token of the read-only ServiceAccount ([installation](installation.md#prepare-each-kasten-cluster)):

```bash
KASTEN_LIVE_ENDPOINT=https://api.cluster.example:6443 KASTEN_LIVE_TOKEN_FILE=vspc-kasten-reader.token KASTEN_LIVE_CA_FILE=api-ca.pem dotnet test tests/Service.Tests --filter LiveClusterTests --logger "console;verbosity=detailed"
```

The first build writes `src/Service/plugin.manifest.xml` from the properties of `Service.csproj`. Git
ignores it, and a later build does not write it again. After a change of a manifest property of
`Service.csproj` (for example `PluginId`, `PluginProductName`, `PluginHttpPort` or
`PluginSupportsConfigurationBackup`), delete it and build again. `packaging/build.mjs` deletes it before
every package build.

## Build the package

```bash
node packaging/build.mjs
```

The script builds the UI, then runs `VspcPack`, which writes the manifest, the nuspec with its
dependency on `Veeam.VSPC.Plugin.SDK` 9.4.0.37477, `rest-specification/api.json` and the localization
bundles. The package is written to `build/`.

`VspcPack` packs the build output of the service as is, and VSPC starts
`VspcKastenPlugin.Service.exe`. On Windows one build does it. On macOS and Linux the script builds twice:
a build for the local system exports `api.json` (the export runs the host), then a `win-x64` build packs
the Windows launcher with that file (`SkipPluginRestSpecExport` and `PluginRestSpecPath` of the SDK).
The script refuses a package without `VspcKastenPlugin.Service.exe`.

The script refuses a package that holds a certificate or key file, or whose REST specification
(`api.json`) has a path outside `/api/v1/kasten/` besides the SDK locale route: VSPC forwards a browser
call to the service when its path contains a path of the specification.

Check the manifest with the SDK validator (from `sdk-drop/extracted/redist`, through `nuget.config`):

```bash
dotnet tool install --tool-path .tools Veeam.VSPC.Plugin.Tool --version 9.4.0.37477 --configfile nuget.config
```

```bash
.tools/vspc-plugin validate src/Service/plugin.manifest.xml
```

To sign the package, set `VSPC_SIGN_CERT` to a `.p12` file and `VSPC_SIGN_PASSWORD` to its password.
`VSPC_SIGN_TIMESTAMPER` optionally sets a timestamp server.

A self-signed certificate for test servers:

```bash
openssl req -x509 -newkey rsa:3072 -sha256 -days 90 -keyout key.pem -out cert.pem \
  -subj "/CN=VSPC Kasten plugin TEST ONLY" \
  -addext "basicConstraints=critical,CA:FALSE" \
  -addext "keyUsage=critical,digitalSignature" \
  -addext "extendedKeyUsage=critical,codeSigning"
```

```bash
openssl pkcs12 -export -inkey key.pem -in cert.pem -out sign.p12
```

Keep the certificate and its password outside the repository.

## Release

1. Raise `PluginVersion` in `src/Service/Service.csproj` and `version` in `src/UI/package.json`, and
   add the version to `CHANGELOG.md`.
2. Run the tests: `dotnet test tests/Service.Tests` and, in `src/UI`, `npm run check-types` and
   `npm test`. With a lab cluster, also run `LiveClusterTests`.
3. Build and sign: `node packaging/build.mjs` with `VSPC_SIGN_CERT` and
   `VSPC_SIGN_PASSWORD` set.
4. Install it on a lab VSPC and go through the [checklist](installation.md#checklist-on-a-vspc-server).
5. Tag the commit (`v0.3.0`) and attach the package to a GitHub release.

There is no CI build: the SDK and the UI kit cannot be published, so a public runner cannot build the
service or the UI.

## Translations

UI texts are in `src/UI/src/locales/<lang>/other.json`. The English file must hold every key that the
shared UI components read: `npm run check-types` fails otherwise. `npm test` fails when a key or a
variable differs between English and French.

French reaches the package through the service: `src/Service/Locales/locales-manifest.json` lists the
languages, and the bundle builder takes their UI texts from the UI build.

The texts of the service (plugin card, alarms, validation messages) are in `src/Service/Resources.resx`
(English) and `src/Service/Locales/fr/service/overrides.json` (French, keys
`VspcKastenPlugin.Private.Resources:<Name>`). The build generates `Resources.<Name>` and
`ResourcesTemplates.<Name>.Format(placeholder: value)` in the namespace `VspcKastenPlugin.Localized`, and
writes the English strings to `src/Service/obj/Localization/en/service/`. A new text needs an entry in
both files, with the same `{placeholders}`. The audit events and the log lines stay English.
