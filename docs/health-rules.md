# Health rules

How the plugin turns the last read of a cluster into a state. These rules are a choice of this project,
not a Kasten definition. The code is `src/Service/Kasten/ClusterHealth.cs`; each rule has a test in
`tests/Service.Tests/MonitoringTests.cs`.

## When the clusters are read

A job of the SDK (`ClusterStatusJob`) reads every cluster 15 seconds after the service starts, then
every 5 minutes, four clusters at a time. The result stays in memory: a restart shows every cluster as
`Unknown` until the first read. The pages and the plugin card read this cache, never a cluster.
`POST /api/v1/kasten/clusters/{id}/refresh` reads one cluster at once.

An operator changes the schedule under `VspcPlugin:Jobs:ClusterStatusJob` (`Interval`,
`InitialDelay` or `Cron`), and the values below under `Kasten` (for example `Kasten:ReportMaxAgeHours`),
in the plugin configuration. The SDK reads these keys from the service configuration
(`appsettings.json` beside the service, or environment variables such as
`Kasten__ReportMaxAgeHours`); how to set them on a VSPC server without editing the installed files is
not verified.

## States

| State | Meaning |
|---|---|
| `Unknown` | Not read since the service started |
| `Healthy` | No reason below |
| `Warning` | Only reasons marked Warning |
| `Critical` | At least one reason marked Critical |

## Reasons

| Reason | Level | Rule |
|---|---|---|
| `TokenRejected` | Critical | The token is past its expiry, or the cluster answered `401` |
| `TokenExpiringSoon` | Warning | The token expires within `TokenWarningDays` (14) |
| `ClusterUnreadable` | Critical | The policies could not be read for another reason than the token or a permission: network, certificate, timeout, redirect, `404`, unexpected answer |
| `ReadIncomplete` | Warning | Another read failed (for example `403` on one resource), or a list was cut at `MaxPages` |
| `ActionsFailed` | Critical | A run, backup or export action in the window (`ActionsWindowHours`, 24) is in the Kasten state `Failed` |
| `ActionsRetrying` | Warning | An action in the window is in `AttemptFailed` |
| `PolicyInvalid` | Warning | A policy has a `status.validation` other than `Success` |
| `ProfileInvalid` | Critical | A profile has `status.validation` `Failed` |
| `LicenseNotValid` | Critical | The latest report gives a license status other than `Valid` |
| `ReportMissingOrOld` | Warning | No report, or the newest is older than `ReportMaxAgeHours` (48). Not raised when the reports could not be read: that is `ReadIncomplete` |

Paused policies and `Skipped` actions are counted and shown, not reported.

Tested on the test cluster (OpenShift 4.22, Kasten 9.0.13): `Healthy`. The other reasons are tested
with simulated answers only. Kasten documents the states `Failed` and `AttemptFailed`; the license
status values other than `Valid` were not seen.

## The plugin card

The card on the Plugins page of VSPC tells the problems of the plugin, not the state of the backups,
because VSPC raises its built-in alarm "Plugin state" from it:

| Issue code | Level | When |
|---|---|---|
| `kasten.token-rejected` | Error | A token is expired or rejected |
| `kasten.token-expiring` | Warning | A token expires soon |
| `kasten.cluster-unreadable` | Error | A cluster cannot be read |
| `kasten.read-incomplete` | Warning | Part of a cluster cannot be read |
| `kasten.status-job-failed` | Error | The last run of the job failed |

No cluster gives `NotConfigured`; any issue gives `ConfiguredWithIssues`; otherwise `Configured`.
A failed backup on a cluster shows on the plugin pages only.
