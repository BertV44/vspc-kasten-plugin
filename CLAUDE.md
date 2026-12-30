# CLAUDE.md

VSPC custom plugin that shows the state of several Kasten K10 clusters.
Administrators only, strictly read-only. Community project, not supported by Veeam.

## Conventions

- Everything in the repository is professional English. No em dashes.
- UI is English by default, French from the browser language (the 9.4 shell may then switch to the
  portal language).
- Use `oc`; public documentation also gives the `kubectl` equivalent.
- Never invent an endpoint, field, metric or gRPC message.
- Always separate what is tested from what is assumed. Exception: the VSPC 9.4 server tests are the
  owner's; the docs carry no "not tested on VSPC" warning.
- Targeted fixes rather than full rewrites.

## Rules

- No command that changes a cluster, a VSPC or a remote repository without
  explicit approval. This includes `git push`.
- Stop at the end of each step and wait for approval.
- `sdk-drop/` holds the proprietary SDK. Never commit it, the UI Kit or any
  certificate.

## Decisions

- License: Apache 2.0.
- Target: VSPC 9.4 only, plugin SDK 9.4.0.37477 (.NET way). A package installs only on the same
  major.minor. VSPC 9.3 is dropped; its hosting proof stays in Git history (`f707875`).
- SDK deviations: `docs/sdk-deviations.md`.
- SDK files are never committed. Build reads them from `sdk-drop/extracted` (the extracted folder
  `Veeam.VSPC.Plugin.Template-9.4.0.37477`).
- Always label the plugin as a community plugin, not supported by Veeam.
- Pushing to the working branch and `main` is approved.
- VSPC access: REST API key and gRPC are both probed at step 2. Drop the key if gRPC is enough.
- Access: Portal Administrator and Portal Operator only (policy `ProviderAdministrators`).
- Per-policy alarms are opt-in (setting `PerPolicyAlarmsEnabled`, off by default; template
  `kasten.policy-failed`). The reader ServiceAccount also gets `get` and `list` on `restorepoints`
  (`apps.kio.kasten.io`) for restore point freshness; secrets, namespaces and restoreactions stay refused.
- Token lifetime 90 days and warning 14 days before, both configurable.
- Kasten target: 9.0 (lab oc01: OpenShift 4.22, Kasten 9.0.13). Data sources and what is tested:
  `docs/data-sources.md`.
- Clusters are SDK connections (token `[PluginSecret]`), not settings. SDK connection routes are not
  mapped. Cluster changes: Portal Administrator only. The configuration backup holds the clusters
  without their tokens (`ClusterConfigurationPart`); the SDK connections part is not registered.
- Clusters are read by an SDK job into an in-memory cache; pages and the plugin card read the cache.
  Health rules: `docs/health-rules.md`. The plugin card reports plugin problems only, not backup state.
- One VSPC alarm per cluster (`kasten.cluster-health`), raised with its health and resolved when
  healthy or removed. Knowledge texts in English. No update stream listener: the next read reopens an
  alarm resolved while its problem lasts.
- UI component tests use Testing Library (approved dev dependency), in jsdom.
- README names the author: Bertrand Castagnet (BertV44). The pictures in `docs/images/` are screenshots
  of VSPC 9.4 with the lab cluster oc01, cropped below the portal header. The static mockup is removed.
- TLS to clusters: CA saved per cluster (no SDK thumbprint pin), redirects off, GET-only guard.
- Company link: a cluster may be linked to one VSPC company (`companyUid`). It sets the organization of the cluster
  and policy alarms and of the audit events, and is the company billing reports for. It never changes who sees
  the plugin pages (Portal Administrator and Portal Operator only). The company list comes from the service
  (`IVspcCompanies`, plugin API key), never from the browser.
- Billing: off by default (`BillingEnabled`). One charge, "Kasten protected namespaces" (Units, Average), reported
  daily (01:30 UTC) per company on its default location: application namespaces with a restore point that is not
  stale, from clusters linked to a company. A company with any cluster lacking a complete recent read is skipped.
  Turning it off stops the reports and keeps the charge registered. Prices are set in VSPC subscription plans.
- Plugin ID `cd6578cd-c57d-4e27-a492-5acdd8d763bf` (same UUID as `CD6578CDC57D4E27A4925ACDD8D763BF`,
  never change), package ID `VspcKastenPlugin`, plugin name `Kasten K10`, port 33927.

## Steps

1. Plan (approved)
2. Hosting proof (approved)
3. Data proof (approved)
4. Backend (approved)
5. UI (approved)
6. Package and documentation (approved)

## Commands

```bash
(cd src/UI && npx --yes npm@11 ci && npm run check-types && npm test && npm run build:production)
dotnet test tests/Service.Tests
node packaging/build.mjs   # installable win-x64 package, from any OS
```
