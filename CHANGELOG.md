# Changelog

Versions of the package (`PluginVersion` in `src/Service/Service.csproj`). VSPC installs a version only
when it is higher than the installed one.

## 0.5.0 (unreleased)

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
