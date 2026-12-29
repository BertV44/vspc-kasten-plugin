# Changelog

Versions of the package (`PluginVersion` in `src/Service/Service.csproj`). VSPC installs a version only
when it is higher than the installed one.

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
