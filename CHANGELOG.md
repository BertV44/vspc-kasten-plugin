# Changelog

Versions of the package (`PluginVersion` in `src/Service/Service.csproj`). VSPC installs a version only
when it is higher than the installed one.

## Unreleased

- Documentation: the README and the user guide show screenshots of VSPC 9.4 with the lab cluster oc01
  (`docs/images/`). The static mockup (`mockup/`) is removed.

## 0.6.0

A group of its own in the Home menu, licensed nodes, and a layout after the Config Drift plugin. No new
dependency, no new database migration, no new cluster permission.

- Home menu: the summary page moves from the Monitoring group to a group of its own, Kasten K10, at the
  bottom of the menu, as the entry Summary (`layout-config/summary-page-config.json`, `groupId`
  `KastenK10`). Same roles, same page.
- Licensed nodes: the overview carries `nodeCount` and `nodeLimit` from the latest Kasten report
  (`results.licensing`). The Clusters page has a Nodes column ("1 of 505") and a line above the grid with the
  nodes in use over every cluster and the clusters without a count. The summary page has a License
  consumption widget with the same total. Only the counts are added, not the limits. The read history does
  not keep the license (no new migration): a row from the history has no count until the first read.
- Layout, after the Config Drift plugin: the summary page starts with three cards (the clusters to look at,
  Critical then Warning with their first reason; the failed actions of the last 24 hours; the number of
  clusters, tokens to renew, paused policies and nodes in use), then the health and license widgets side by
  side. The Settings page puts each group in a white panel, with the help in smaller grey text at a
  readable width. Only the browser changes: the cards read the same overview.

## 0.5.1

Hardening from independent reviews. No new feature, no new dependency, no new database migration.

- History trend route: a history file that cannot be read now gives a `503` in the VSPC error body (the
  SDK maps `PluginConnectionException` to it) and an error in the service log, instead of an unclassified
  `500`. A cancelled request stays a cancellation. The other history calls still never fail a read.
- Retention: `Kasten:HistoryDays` is used within 30 to 365 (`KastenOptions.EffectiveHistoryDays`). A
  smaller value is raised to 30, so that the 30-day trend is never silently shorter than asked, and a
  larger one is cut to 365. Decision: the value is raised, not refused, and the trend has no
  `availableDays` field. Documented in `docs/health-rules.md`.
- Details of a cluster after a restart: `GET /api/v1/kasten/clusters/{id}/status` falls back to the last
  recorded read, as the overview does, until the first read. The answer has `fromHistory` true, the
  recorded health, `checkedAt` and `k10Version`, and no `status` (the history keeps counts only). No alarm
  uses it. The panel says "from history" and explains that Refresh reads the cluster. New fields of
  `ClusterDetail`: `fromHistory`, `checkedAt`, `k10Version` (only with `fromHistory`).
- Per-policy alarms: each alarm raised in a pass is remembered right after VSPC accepted it, so that a
  cancellation in the middle of the loop (service stop) no longer loses the ones already raised, which
  could then not be resolved later.
- Success rate in the trend: the share is rounded to a whole number of billionths before it is cut to a
  tenth of a percent, so that floating point error cannot show 0.1 less. The cut-down rule is unchanged
  (99.96 shows 99.9). English text "{{rate}}%" (no space); French keeps the space, now a no-break space.
- Tests: the history trend, latest read and prune queries are checked with `EXPLAIN QUERY PLAN` (an index
  is used, no sort in memory); a read that finishes after the address, the Kasten namespace or the token
  changed is dropped, by the job and by Refresh; a cancellation in the per-policy alarms; the retention
  range; the 503 of a broken history file; the details from history (service and panel); Save and Test
  disabled while a request is in flight (dialog). A date comparison in `UiContractTests` that could fail
  around UTC midnight is now deterministic. The read race tests wait for the first request of the cluster under
  test (its own token) instead of polling for 5 seconds, which a busy machine could exceed while the job read the
  other clusters of the test host; the UI tests get a 30 second budget, above the 5 second `waitFor`.
- Documentation: `GET /api/v1/kasten/session` is kept as the hosting check of the installation guide
  (the UI no longer calls it); the guide now lists it with its purpose.

## 0.5.0

- Settings page and API: `GET /api/v1/kasten/settings` (Administrator, Operator) and
  `PUT /api/v1/kasten/settings` (Portal Administrator, audited with the fields that moved). The
  settings are an SDK settings object, in the configuration backup. A second menu entry, Settings,
  shows them; a Portal Operator reads them. The service reports which optional features it offers
  (`features`); per-policy alarms and billing are true (toggles shown).
- Company link: a cluster can be linked to one VSPC company (optional `companyUid` in the add and edit
  dialog, a searchable list read by the service). The cluster alarm, the policy alarms and the audit
  events of the cluster then use that company as their organization, so that its administrators see them
  in VSPC (per the SDK docs; not verified on a VSPC server). Who sees the plugin pages does not change:
  Portal Administrators and Portal Operators only. New route `GET /api/v1/kasten/companies` (Portal
  Administrator; uid and name, at most 500, `truncated`), read through the SDK facade `IVspcCompanies`
  with the plugin API key (never from the browser). A company that VSPC does not return is refused with
  `400`, a VSPC that does not answer with `502`; a company that disappears later is kept and shown as
  unknown. Changing the company resolves the raised alarms of the cluster, which the next read raises
  again for the new company. The configuration backup carries `companyUid` (no token). New Company column
  (hidden by default) and a Company line in the details panel. English and French texts.
- Billing, off by default (setting `BillingEnabled`, toggle now shown): one charge, "Kasten protected
  namespaces" (category "Kasten K10 (community plugin)", measure Units, aggregation Average), registered
  at start and when the setting is turned on, and a daily job (`BillingUsageJob`, `30 1 * * *` UTC,
  `VspcPlugin:Jobs:BillingUsageJob:Cron` to change it) that reports, for each company with a linked
  cluster, the number of application namespaces with a restore point that is not stale, on the default
  location of the company, for the UTC day, from the last read of each cluster. Clusters of one company
  add up. A company is left out when any of its linked clusters has no complete recent read (no read in
  the last hour, no restore point section, an error in it, or a cut list), or has no default location
  in VSPC. A cluster without a company is never reported. Prices are set in the VSPC subscription plans.
  Turning billing off stops the reports and keeps the charge registered. Not verified on a VSPC server
  (invoice lines).
- The manifest key `PluginApiKeyMethod` (`autoGenerated`, the SDK default) is now written out in
  `Service.csproj`: the service reads the companies and saves usage with the plugin API key.
- Restore point freshness per application namespace: a seventh read-only list, the cluster-wide
  `apps.kio.kasten.io/v1alpha1/restorepoints` (allow-list, guard and tests extended), summarized in the
  service per application namespace (newest restore point, count, policies; at most 200 namespaces, the
  oldest first). Only namespaces with at least one restore point are covered: Kasten does not list
  unprotected applications for the plugin, and the ServiceAccount cannot list namespaces. New option
  `Kasten:RestorePointMaxAgeHours` (48) and health reason `RestorePointsStale` (Warning), with English and
  French texts, a Restore points section in the details panel and a row in `docs/health-rules.md`. A `403`
  on restore points is `ReadIncomplete`, not an unreadable cluster, and the panel says which right is
  missing. Observed on Kasten 9.0.13 only. **Upgrade note**: apply `deploy/vspc-kasten-reader.yaml` again
  on every cluster (new rule on `restorepoints`); `scripts/verify-kasten-access.sh` now expects restore
  points to be readable while Secrets and RestoreActions stay refused.
- Alarm per failed policy, opt-in (setting `PerPolicyAlarmsEnabled`, off by default): one alarm of the
  template `kasten.policy-failed` (severity Error, object the policy) for each policy whose last run is
  `Failed` and that is not paused. It resolves when the last run no longer fails, when the policy is
  paused or deleted, when the cluster is removed and when the setting is turned off. The alarms raised are
  kept in memory: after a restart the service cannot list them. The cluster alarm is unchanged. Not
  verified on a VSPC server, nor against a real failed run on Kasten.
- Summary on the portal Home menu: an internal page (`kastenSummary`, entry in
  `layout-config/page-config.json`, Portal Administrator and Portal Operator) shows the number of
  clusters per health state as a donut with its legend, refreshed every minute, and a link that opens
  the plugin window. Not verified on a VSPC server.
- Summary e-mail, off by default (setting `SummaryEmailEnabled`): a daily job (`SummaryEmailJob`,
  `0 7 * * *` UTC, `VspcPlugin:Jobs:SummaryEmailJob:Cron` to change it) sends one message to the portal
  administrators through the VSPC mail pipeline: the number of clusters per state, and a table of
  cluster, health, reasons and token expiry (cut at the table limit of VSPC, with a caption). With
  `SummaryEmailOnlyWithProblems` (default on) nothing is sent while every cluster is Healthy. Nothing is
  sent when VSPC cannot send e-mail. A failure is logged and never fails the job. Not verified on a
  VSPC server.
- Configuration backup of the clusters without their tokens: the plugin writes its own part,
  `kasten-clusters`, with the id, name, address, namespace and CA of each cluster, and the manifest now
  declares the configuration endpoint (`PluginSupportsConfigurationBackup`). An import replaces the
  clusters, keeps a saved token only while the address and the CA are unchanged, and runs twice with the
  same result. A restored cluster shows the token as Missing, is skipped by the job, is reported on the
  plugin card, and accepts a token through Edit. A manual Refresh, a test and a save without a token are
  refused for it. Not verified on a VSPC server.
- The overview is built by one service shared by the page and the e-mail (no change of its answer).
- Read history: every read (job or Refresh) adds one row to a plugin-local SQLite file
  (`kasten-history.db`, EF migration `ReadHistoryInitial`): health state and reasons, failed, completed
  and skipped counts per kind of action, policy counts, Kasten version. No token, no names, no error
  text. Kept 30 days (`Kasten:HistoryDays`), deleted with the cluster. After a restart the overview
  shows the last recorded read, marked "from history", until the first read; it raises no alarm and does
  not change the plugin card. Not verified on a VSPC server (the purge steps are tested, not the
  endpoint).
- Trends in the details panel: `GET /api/v1/kasten/clusters/{id}/history?days=7|30`
  (Administrator, Operator) gives one entry per UTC day (reads, worst health, peak failed and completed
  counts of the 24 hour window, never summed) and the success rate over the period. The panel shows it
  as a table with a 7 or 30 days selector. English and French texts.

- Test button in the cluster dialog (`POST /api/v1/kasten/clusters/test`, Portal Administrator): reads
  the Kasten policies with the address, token and CA of the dialog, or with the saved token of the
  cluster being edited while the address and the CA are unchanged. Saves and audits nothing, never
  returns the token. English and French texts.
- The texts of the service (plugin card, alarm name, description, resolve comments and knowledge texts,
  validation messages) come from `Resources.resx` with French translations in the SDK localization
  bundle, so they follow the portal language. Not verified on a VSPC server.

## 0.4.0

- One VSPC alarm per cluster, Kasten cluster health: a warning for Warning, an error for Critical,
  resolved when the cluster is healthy or removed. The plugin card shows Configuration failed when the
  cluster alarms already tell its issues.
- The cluster dialog now refuses to save a new address or CA without the token typed again; the
  service already refused it.
- UI component tests with Testing Library.

## 0.3.0

First complete version.

- Clusters page: health of each cluster, details panel, add, edit and remove dialogs for the Portal
  Administrator, read access for the Portal Operator. English and French.
- Read-only access to the Kasten API through the Kubernetes API with a dedicated ServiceAccount
  (`deploy/vspc-kasten-reader.yaml`). The token is encrypted at rest and never returned.
- TLS validated against the CA saved with each cluster; no redirect followed; only GET on six Kasten
  paths.
- A job reads every cluster every 5 minutes; health rules in `docs/health-rules.md`.
- Plugin card: not configured, or the clusters that cannot be read and the tokens to renew.
- Tested against OpenShift 4.22 with Kasten 9.0.13.

## 0.2.0

Hosting proof on the VSPC 9.4 plugin SDK: registration, mutual TLS, user role over gRPC and REST.
