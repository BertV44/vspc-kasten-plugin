# SDK deviations

Differences between the VSPC 9.4 Plugin Template (SDK 9.4.0.37477, KB4311), the project
specification and observed behavior.

Status values: `Accepted` (agreed and implemented), `Proposed` (not implemented yet),
`Verified` (tested on a live VSPC).

Target: VSPC 9.4. A package built on SDK 9.4 installs only on VSPC 9.4.x. VSPC 9.3 is no longer
targeted: the 9.3 hosting proof stays in the Git history (commit `f707875`).

## Template and project

| # | SDK says | Project does | Status |
|---|---|---|---|
| 1 | A C# service uses the .NET plugin SDK for registration, mutual TLS, identity, health, logs and purge | Same. The hand-written 9.3 hosting code is deleted | Accepted |
| 2 | Layout `dotnet/`, `ui/`, and `redist/` and `npm_packages/` committed in the plugin repository | Layout `src/Service`, `src/UI`. `nuget.config` and `src/UI/package.json` read the packages from `sdk-drop/extracted`, which is never committed | Accepted |
| 3 | Default policy admits the provider and reseller administrators and operators | Named policy `ProviderAdministrators`: Portal Administrator and Portal Operator only. `page-config.json` and the UI role configs list the same two roles | Accepted |
| 4 | `pluginId` is a lower-case hyphenated UUID; the manifest validator refuses 32 hex digits | `cd6578cd-c57d-4e27-a492-5acdd8d763bf`, the same UUID as `CD6578CDC57D4E27A4925ACDD8D763BF` | Accepted |
| 5 | Nuspec author and copyright default to Veeam | `Authors` and `Copyright` set to the community project | Accepted |
| 6 | The template uses `AddVspcPluginRestConventions` and a generated REST API (`WebUi/spec/swagger.json`) | `AddVspcPluginRestConventions` with hand-written controllers, no generated API. Errors use the VSPC REST error body (`ApiErrors` for the answers a controller chooses, the SDK filter for the rest). The UI types are hand-written, as in the template UI | Accepted |
| 7 | The template UI loads English only, and the core module follows the portal language | The UI starts in the browser language (`navigator.languages`). The core module then switches to the portal language (`@veeam-vspc/shared` source) | Accepted |
| 8 | Non-English UI texts are served by the service from its localization bundles | `src/Service/Locales/locales-manifest.json` lists `en` and `fr`. The bundle builder takes the French texts from the UI build into `fr_bundle.zip` | Accepted |
| 9 | Build the package on the operating system of the VSPC server | Built for win-x64 from any OS. Outside Windows, `packaging/build.mjs` exports `api.json` with a local build, then packs a `-r win-x64` build with `SkipPluginRestSpecExport=true` and `PluginRestSpecPath` (a `win-x64` build cannot run the export on macOS: exit code 134) | Accepted |

## Template code not reused as is

| # | Template behavior | Project behavior |
|---|---|---|
| 10 | Sample pages, wizards, settings, jobs, alarms, billing, agent half | Two pages, Clusters (grid, details side panel, add and edit dialog) and Settings (toggles), one internal page in the Home menu (summary), two jobs (status, summary e-mail), the status source, one alarm template, the settings object. No billing or agent half |
| 11 | UI tests with Testing Library, i18next hot reload in development | Vitest with Testing Library in jsdom for the page, the dialog and the panel, plus plain tests for the locale files and the form checks. No development server setup |
| 12 | Template configuration files carry no license | Not copied. The project's own files cover the same settings |
| 20 | The template's `usePluginApi`, `errorMessage`, `StatusCell` and `GridDateColumn` | Written again for this plugin in `src/UI/src/api.ts`, `errors.ts` and `views/status.tsx`, from the rules of the SDK UI docs |
| 21 | Service texts in `Resources.resx`, French in `Locales/fr/service/overrides.json`, read through `Resources.<Name>` and `ResourcesTemplates.<Name>.Format(...)` (namespace `VspcKastenPlugin.Localized`) | Same mechanism, no deviation. The plugin card messages, the alarm name, description and resolve comments, the knowledge texts and the 400 and test messages of the controller are localized. Kept English on purpose: the alarm template name `Kasten cluster health` (the SDK docs, `platform/operability.md` and `dotnet/integrations.md`, keep the template name constant, as VSPC does), the alarm object type, the audit event texts and the log lines. The English text is checked by the build (`obj/Localization/en/service/`) and the tests; the French text is not exercised by any test, because a test host has no portal language. Not verified on a VSPC server | Accepted |

## Clusters and calls to the clusters (step 3)

| # | SDK says | Project does | Status |
|---|---|---|---|
| 13 | `MapPluginConnections` maps `/api/v1/connections` (list, save, delete, test, trust, reveal) behind the default policy | Not mapped: the default policy admits resellers, and `reveal` returns the token in clear to every admitted role. The clusters are SDK connections (`AddPluginConnections`, token `[PluginSecret]`) behind routes of the plugin under `/api/v1/kasten/clusters`, without any reveal. The SDK test route is replaced by `POST /api/v1/kasten/clusters/test`, which also tests a cluster that is not saved yet (the dialog) and applies the save rules and the saved-token rule of Update. `KastenClusterProbe` shares its code (`KastenClusterTester`, item 22) | Accepted |
| 14 | One authorization policy for every route | Reads use `ProviderAdministrators`. Adding, changing, removing and testing a cluster also require the policy `PortalAdministrator` (Portal Administrator only) | Accepted |
| 15 | `AddVspcPluginHttpClient` validates the server certificate against the trust store, else against one pinned SHA-256 thumbprint per client | The plugin replaces the validation callback of the SDK handler (`ClusterTrust`): trust store first, else the chain must end at the CA saved with the cluster for that host name, and the name must match. Reason: an OpenShift API certificate lived 30 days on the test cluster, so a pin would break at each renewal, and one client serves every cluster. Validation is never turned off | Accepted |
| 16 | The SDK client follows redirects (`AllowAutoRedirect` left at its default) | Turned off for the cluster client. A redirect is reported as an error | Accepted |
| 17 | The SDK client sends whatever the code asks | A handler lets only a GET on the seven listed Kasten paths leave the process (`ReadOnlyGuardHandler`); anything else throws | Accepted |
| 18 | Connections go into the configuration backup with `AddPluginConnectionsConfigurationPart` | Not registered: the archive would hold the tokens in clear text. The plugin writes its own part instead (item 24) | Accepted |
| 19 | The SDK service endpoints and `/content` do not refuse a call with `X-Forwarded-For`, which the platform asks for | `ForwardedCallGuard` answers `403` to such a call on `/api/v1/service/*` and `/content/*`, before the SDK pipeline | Accepted |
| 22 | Every outbound client is created with `AddVspcPluginHttpClient` | The connection test of the cluster dialog (`KastenClusterTester`) creates its own `SocketsHttpHandler` and `HttpClient` for each test, disposed afterwards: no redirect, the same `ReadOnlyGuardHandler`, a 10 second timeout, no retry, and a server certificate check against the candidate CA only (trust store first, name mismatch never accepted; the chain logic is `ClusterTrust.ChainsTo`, shared with the saved clusters). The candidate CA is not trusted yet. The shared client pools connections by host and port and checks the certificate only at the handshake, and `ClusterTrust` is a registry keyed by host, so a test through them could leave a connection validated by an untrusted CA for the next read of a saved cluster (which would send its saved token there), reuse a connection of a saved cluster, and change the trust of concurrent reads. Regression tests in `ClusterTestRouteTests` | Accepted |
| 23 | The template's SQLite store is scoped, filled from the integrated system, and every index leads with the owner (`InventoryDbContext`) | The read history (`ReadHistoryDbContext`, `kasten-history.db`) is a singleton store, with no owner column: the clusters belong to the provider only, and every query and index leads with the cluster id (a GUID). It is history that nothing rebuilds, kept 30 days and not exported as a configuration part: a purge or a restore starts it again. Migration `ReadHistoryInitial` made with `dotnet ef` (EF_DESIGN switch in `Service.csproj`, as in the template). `PluginUseDb` stays false | Accepted |
| 24 | The SDK part for connections exports every field of the connection, secrets in clear, and import replaces them | `ClusterConfigurationPart` (`kasten-clusters`, registered with `AddPluginConfigurationPart`) exports id, name, address, namespace and CA as `clusters.json`, no token and no token date. Import replaces the clusters (the clusters of the archive are saved, the others deleted), validates every entry before it changes anything, keeps a saved token only while the address and the CA stay the same (the rule of the cluster dialog), and gives the others no token; running it twice gives the same state. The SDK connection observers are not told (the plugin registers none): the part clears the status cache of the clusters it saves, and leaves the removed ones in it so that the next run of the status job resolves their alarms and deletes their history. The plugin manager restores while VSPC is stopped and restarts the plugin, so the cache is empty then: the alarm of a cluster that the restore removes, or of a cluster whose token it drops, stays open in VSPC until it is resolved there. A cluster with no token is skipped by the job, reported on the plugin card (`kasten.token-missing`) and refused by Refresh, Test and a save without a token. `PluginSupportsConfigurationBackup` is true, so the manifest names the endpoint (the generated `plugin.manifest.xml` of an earlier build has to be deleted so that the build writes it again). Tested with the real host; the plugin manager restore is not verified on a VSPC server | Accepted |
| 25 | The template's settings page and `AddPluginSettings` per owner, with one toggle per feature | `KastenSettings` for the provider owner, registered with `AddPluginSettingsConfigurationPart`. `GET /api/v1/kasten/settings` also reports `features`; the UI shows a toggle only while its feature is true. This version reports `perPolicyAlarms` as true (read by `ClusterAlarms`, which raises one alarm per failed policy from template `kasten.policy-failed`) and `billing` as false, so the billing setting is stored and read by nothing | Accepted |
| 26 | The template's summary e-mail goes to the owner's administrators and an extra address, from a sync job | `SummaryEmailJob` (`AddPluginJob`, cron `0 7 * * *`, UTC) for the provider only, to `PluginEmailRecipients.PortalAdmins`, through `IPluginEmailNotifier`. `GetEmailCapabilitiesAsync` is asked first and `CanSend` false sends nothing. The table is cut at `MaxTableRows` with a caption, the subject at 255 characters and the table has 4 columns (the 9.4 SDK has no limits for these two, docs `dotnet/integrations.md`). A failed send is logged and never fails the job, so the plugin card does not show the mail pipeline as a plugin fault. The SDK runs a cron job once at start when an occurrence passed while the service was down, so a restart after 07:00 UTC can send that day's e-mail late. Not verified on a VSPC server | Accepted |
| 27 | The template's Home menu page (`pathFromRoot` `["", "home"]`) lists a page for five roles | A second entry in `page-config.json` for the Portal Administrator and the Portal Operator, group Monitoring (`groupKey` MONITORING), `pagePath` `kastenSummary`, with a top-level route of the same path in the role config. The label is the `title` of the file (Kasten K10). The summary page links to the plugin window with a full page load (`Link` with `href` and target top, as the card does); the card adds `?_v=<version>` and this link does not. Not verified in a portal | Accepted |

Items 15 to 17 change the handler that the SDK builds, through `HttpClientFactoryOptions` registered
after `AddVspcPluginHttpClient`. The tests prove that the change takes effect with SDK 9.4.0.37477
(without it, six of the eight status tests fail). A later SDK that builds its handler differently makes
the plugin fail at the first call, not fall back to the SDK default.

## Build tools

- npm 10.9 (Node.js 22) fails on the `file:` overrides of the UI kit with
  `Cannot read properties of null (reading 'edgesOut')`. npm 11 works: `npx --yes npm@11 ci`.
- The SDK runs `vspc-plugin validate` during the build when the tool is on `PATH`. Without it the build
  only warns.
- `VspcPack` runs the host once to export `rest-specification/api.json`. Outside Windows the host needs a
  writable `VSPC_PLUGIN_DATA_ROOT`; `packaging/build.mjs` sets a temporary one.

## Behavior to know

- The SDK believes `X-User-Uid` only on a connection that presents VSPC's certificate. On a test host
  without the certificate, a forged header gets `401` (tested).
- The SDK service routes (`/api/v1/service/...`) do not refuse a call that carries `X-Forwarded-For`.
  The plugin adds that check (item 19), and its routes stay under `/api/v1/kasten/`.
- The REST API key belongs to the user who installed the plugin. The plugin sees what that user sees.
- VSPC calls the purge endpoint before uninstall. The SDK empties the plugin data directory.
- The SDK 9.4.0 brings transitive packages with known vulnerabilities. `Service.csproj` pins patched
  versions, as the template does.
- Plugin alarms: one template, `kasten.cluster-health`. Its knowledge texts, and the alarm name
  and description, follow the portal language (item 21). The template listens to no alarm update stream
  (`SubscribeUpdatesAsync`); an alarm that an operator resolves while its problem lasts comes back at
  the next read, as the SDK rules describe. The plugin offers no alarm switch.
- `[PluginSecret]` encrypts only a `string` property placed directly on the registered type. A token in
  a list inside a settings object would be stored in clear text. This is why the clusters are
  connections, one per cluster, and not a list in the settings.
- The purge empties `<data root>/data` but keeps `dpkeys` (the key ring of `[PluginSecret]`) and `logs`.
- VSPC answers `502` when a proxied request takes more than 30 seconds. The cluster client has a
  10-second timeout and 2 attempts, and a status read stops after 25 seconds; a section that did not
  answer in time carries the error `Timeout`.
- The SDK test host calls VSPC for the audit log; the tests replace `IVspcAuditLog` with a fake.

## Redistribution

- The UI Kit license (`LICENSE.txt` in the SDK) allows distributing UI Kit parts inside the plugin.
  Clause 1.4 lets Veeam examine the source and prohibit distribution when the plugin is distributed to
  third parties.
- The packages in `redist/`, the SDK among them, name no license. `Veeam.AC.REST.Client` carries its
  own EULA. The template source code states no license. None of them is committed: the build reads
  them from `sdk-drop/`. Consequence: a public CI cannot build the service or the UI.
- The project is published and labelled as a community plugin.
