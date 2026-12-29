# Changelog

Versions of the package (`PluginVersion` in `src/Service/Service.csproj`). VSPC installs a version only
when it is higher than the installed one.

## 0.5.0 (unreleased)

- Settings page and API: `GET /api/v1/kasten/settings` (Administrator, Operator) and
  `PUT /api/v1/kasten/settings` (Portal Administrator, audited with the fields that moved). The
  settings are an SDK settings object, in the configuration backup. A second menu entry, Settings,
  shows them; a Portal Operator reads them. The service reports which optional features it offers
  (`features`); per-policy alarms are true (toggle shown), billing is false in this version, so its
  toggle is not shown and its setting is only stored.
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
