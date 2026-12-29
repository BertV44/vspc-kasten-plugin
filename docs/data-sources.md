# Data sources

What the plugin reads on each Kasten K10 cluster, where the fields come from, and what was checked on a
real cluster.

The plugin reads the Kubernetes API of the cluster (`/apis/<group>/v1alpha1/...`), with a ServiceAccount
token that can only `get` and `list` the resources below
([deploy/vspc-kasten-reader.yaml](../deploy/vspc-kasten-reader.yaml)). It does not use the Kasten
dashboard, Prometheus or the `/details` subresources.

## Test cluster

| Item | Value |
|---|---|
| OpenShift | 4.22.24 (Kubernetes v1.35.10) |
| Kasten K10 | 9.0.13, installed by the Red Hat marketplace operator, namespace `kasten-io` |
| Checked on | 2026-12-29 |
| Documentation | <https://docs.kasten.io/latest/api/> (shown as 9.0.13 on that day; `/9.0.13/...` redirects there) |

"Tested" below means read on that cluster with `oc get --raw` and through the plugin
(`LiveClusterTests`, with the read-only ServiceAccount token). "Documented" means read in the Kasten
documentation only.

## Resources

| Resource | API | Path | Scope |
|---|---|---|---|
| Policies | `config.kio.kasten.io/v1alpha1` (CRD) | `namespaces/<kasten ns>/policies` | Kasten namespace |
| Profiles | `config.kio.kasten.io/v1alpha1` (CRD) | `namespaces/<kasten ns>/profiles` | Kasten namespace |
| Reports | `reporting.kio.kasten.io/v1alpha1` (CRD) | `namespaces/<kasten ns>/reports` | Kasten namespace |
| RunActions | `actions.kio.kasten.io/v1alpha1` (aggregated API, `aggregatedapis-svc`) | `runactions` | All namespaces |
| BackupActions | `actions.kio.kasten.io/v1alpha1` (aggregated API) | `backupactions` | All namespaces |
| ExportActions | `actions.kio.kasten.io/v1alpha1` (aggregated API) | `exportactions` | All namespaces |

Backup and export actions live in the namespace of the application, so they are listed across all
namespaces.

## Fields

| Field | Source | Tested | Notes |
|---|---|---|---|
| Policy `spec.frequency` | [policies](https://docs.kasten.io/latest/api/policies/) | Yes | `@daily`, `@hourly` seen |
| Policy `spec.paused` | policies | Yes | Documented as optional, default false. Kasten 9.0.13 leaves it out for an active policy |
| Policy `spec.actions[].action` | policies | Yes | `backup`, `export`, `report` seen. A policy can list `export` twice |
| Policy `status.validation` | policies | Yes | `Success` seen |
| Profile `spec.type`, `status.validation` | [profiles](https://docs.kasten.io/latest/api/profiles/) | Yes | `Location`, `Infra`; `Success` seen |
| Action `status.state` | [actions](https://docs.kasten.io/latest/api/actions/) | Partly | Documented: `Pending`, `Running`, `AttemptFailed`, `Failed`, `Complete`, `Skipped`, `Deleting`. Seen: `Complete`, `Skipped` |
| Action `status.startTime`, `status.endTime` | actions | Yes | |
| Action `status.error.message` | actions | **No** | Documented as present only when the action does not succeed. No action had failed on the test cluster. The plugin also accepts a plain string |
| Labels `k10.kasten.io/policyName`, `k10.kasten.io/policyNamespace` | actions | Yes | On RunActions and on policy-initiated BackupActions |
| Label `k10.kasten.io/appNamespace` | actions | Yes | On BackupActions |
| RunAction `spec.subject` (kind `Policy`) | actions | Yes | Used when the policy labels are missing |
| Report `spec.reportTimestamp` | [reports](https://docs.kasten.io/latest/api/reports/) | Yes | Used to pick the newest report |
| Report `results.general.k10Version`, `clusterName` | reports | Yes | |
| Report `results.licensing.status`, `type`, `nodeCount`, `nodeLimit`, `expiry` | reports | Yes | `expiry` was null, `type` empty |
| Report `results.compliance.*Count` | reports | Yes | |

The Report resource is in **developer preview** according to the Kasten documentation: its schema may
change in a later release.

## Behavior seen on the test cluster

- **Reports.** The default policy `k10-system-reports-policy` writes one report a day. Days are
  missing (no report on 2026-12-27 and 2026-12-28), so the plugin shows the time of the newest report
  rather than assuming it is from today.
- **Applications.** `applications.apps.kio.kasten.io` returned an empty `status` for all 76
  applications, with no `status.state`. The plugin does not read applications; it takes compliance from
  the report.
- **Paging.** `limit` and `continue` work on the CRDs and on the aggregated API: 54 export actions read
  five at a time came back complete. The plugin reads 500 per page and at most 20 pages per resource,
  then marks the result truncated.
- **Retention of actions.** Not known: the oldest action dated from the installation, seven days earlier.
- **TLS.** The API server certificate was signed by the private CA `kube-apiserver-lb-signer` (valid
  ten years) and was valid for 30 days. Renewal by OpenShift is assumed, not observed.
- **Token.** `oc create token --duration=2160h` gave a token whose `exp` is exactly 90 days after `iat`.
  The JWT payload is base64url without padding.
- **Permissions.** With the ServiceAccount of `deploy/vspc-kasten-reader.yaml`: the six lists answered
  `200`; Secrets, RestoreActions, RestorePoints and namespaces answered `403`; `oc auth can-i` answered
  `no` for create, update, patch and delete on policies and for create on RunActions.

## Kept by the plugin

The plugin records, for every read of a cluster, counts and names derived from the resources above
(health, reasons, action counts per kind and state, policy counts, Kasten version) in its own SQLite
file for 30 days ([health rules](health-rules.md#history-and-trends)). It stores no new field from the
cluster, no token and no error text.

## Not read

Prometheus metrics, `/details` subresources, RestorePoints, Applications, the Kasten dashboard API.
