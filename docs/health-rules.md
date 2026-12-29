# Health rules

How the plugin turns the last read of a cluster into a state. These rules are a choice of this project,
not a Kasten definition. The code is `src/Service/Kasten/ClusterHealth.cs`; each rule has a test in
`tests/Service.Tests/MonitoringTests.cs`.

## When the clusters are read

A job of the SDK (`ClusterStatusJob`) reads every cluster 15 seconds after the service starts, then
every 5 minutes, four clusters at a time. The result stays in memory (the cache): the plugin card
and the alarms use only this cache. The pages read it too, and fall back to the history below when it
is empty after a restart. They never read a cluster.
`POST /api/v1/kasten/clusters/{id}/refresh` reads one cluster at once.

An operator changes the schedule under `VspcPlugin:Jobs:ClusterStatusJob` (`Interval`,
`InitialDelay` or `Cron`), and the values below under `Kasten` (for example `Kasten:ReportMaxAgeHours`),
in the plugin configuration. The SDK reads these keys from the service configuration
(`appsettings.json` beside the service, or environment variables such as
`Kasten__ReportMaxAgeHours`).

## States

| State | Meaning |
|---|---|
| `Unknown` | Not read since the service started, or never read because the cluster has no token (the token state is then Missing) |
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
| `RestorePointsStale` | Warning | An application namespace has restore points and the newest one (`status.actionTime`, else `creationTimestamp`) is older than `RestorePointMaxAgeHours` (48) |

Paused policies and `Skipped` actions are counted and shown, not reported.

**Restore points.** `RestorePointsStale` looks only at namespaces that have at least one restore point:
a namespace without any is not listed by Kasten for the plugin's account (the report only counts it, in
`results.compliance`), so it cannot be called stale. The rule counts every namespace, also the ones cut
from the list the browser gets. A `403` on restore points (a ServiceAccount from before 0.5.0 that was not
given the new right) is a partial read: it gives `ReadIncomplete` (Warning), never `ClusterUnreadable`,
the other sections still show, and the details panel says that the right `restorepoints` is missing and
that `deploy/vspc-kasten-reader.yaml` must be applied again. A list cut at `MaxPages` also gives
`ReadIncomplete`. The history records the reason (`restore-points-stale`) and nothing else: no count of
stale namespaces (it would need a schema migration, left for a later version).

Tested on the test cluster (OpenShift 4.22, Kasten 9.0.13): `Healthy`. The other reasons are tested
with simulated answers only. Kasten documents the states `Failed` and `AttemptFailed`; the license
status values other than `Valid` were not seen.

## Alarms

Each cluster has one VSPC alarm, **Kasten cluster health**, that follows its state after every read
(by the job or by Refresh):

| State | Alarm |
|---|---|
| Critical | Raised with the severity Error |
| Warning | Raised with the severity Warning |
| Healthy | Resolved |
| Unknown (not read yet) | Unchanged |

- Activation id `kasten.cluster-health.<cluster id>`, so a restart or a new read updates the same alarm.
- Object: the cluster (type `Kasten cluster`, its name and id). Organization: the company the cluster is
  linked to, if any (per the SDK docs the alarm is then in that company's scope and its administrators see
  it); with no company, no organization: the provider's alarm. If VSPC refuses an activation that carries a
  company, the plugin logs it and raises the alarm again without an organization. The SDK docs do not say
  that an activation can move to another organization, so when the company of a cluster changes the raised
  alarms (cluster and policy) are resolved and the next read raises them again for the new company. Not
  verified on a VSPC server.
- The description lists the reasons in the portal language (English or French); the alarm name ends with
  the state, in the same language. The template name, `Kasten cluster health`, stays English.
- Removing a cluster from the plugin resolves its alarm.
- An operator who resolves an alarm while the problem lasts sees it again at the next read, within
  5 minutes.
- A refused or failed alarm call is logged and never fails the read.

### Alarm per failed policy (opt-in)

With the setting **Raise a VSPC alarm per policy** on (Settings page, Portal Administrator, off by
default), the plugin raises one more alarm for each policy whose last RunAction is in the Kasten state
`Failed`, besides the cluster alarm, which does not change:

- Template `kasten.policy-failed` (name `Kasten policy failed`, in English), severity Error.
- Activation id `kasten.policy-failed.<cluster id>.<policy name>`, the policy name with every character
  other than `A-Z a-z 0-9 . _ -` replaced by `_` (so no `:`, which VSPC splits alarm keys at).
- Object: the policy (type `Kasten policy`, name `<cluster name>/<policy name>`, a stable id). The same
  organization as the cluster alarm (the linked company, else none).
- The description gives the error of the run when Kasten reported one (`status.error.message`, not seen on a
  real failure yet).
- A **paused** policy raises no alarm. The last run of a policy is its newest RunAction, found by the policy
  labels or `spec.subject`, as in the details panel.
- **Resolved** at the next read when the last run is no longer `Failed` (a later run succeeded or was
  skipped), the policy is paused or deleted, or the setting is turned off (at once on save, for every
  alarm the service knows), and when the cluster is removed.
- When the policies or the run actions of a cluster cannot be read, or the run list is cut, no alarm is
  resolved: the state is unknown.
- The alarms raised are kept **in memory** (`ClusterStatusCache`). After a restart of the service the plugin
  cannot list the alarms it raised: an alarm whose policy has recovered during the downtime, or whose
  setting was turned off, stays active in VSPC until it is resolved there; a policy that still fails
  re-activates the same alarm. Not verified on a VSPC server.
- Each read activates again every alarm whose policy still fails (every 5 minutes, and on Refresh), as the
  SDK rules ask: the same activation id updates one alarm. An alarm that an operator resolved while the
  policy still fails comes back at the next read. The cost is one alarm call per failing policy and read.

## The plugin card

The card on the Plugins page of VSPC tells the problems of the plugin, not the state of the backups,
because VSPC raises its built-in alarm "Plugin state" from it:

| Issue code | Level | When |
|---|---|---|
| `kasten.token-rejected` | Error | A token is expired or rejected |
| `kasten.token-expiring` | Warning | A token expires soon |
| `kasten.cluster-unreadable` | Error | A cluster cannot be read |
| `kasten.read-incomplete` | Warning | Part of a cluster cannot be read |
| `kasten.token-missing` | Warning | A cluster has no token (restored from a configuration backup). It is not read, so it has no alarm |
| `kasten.status-job-failed` | Error | The last run of the job failed |

No cluster at all gives `NotConfigured` (a cluster without a token counts as a cluster); no issue gives `Configured`. With issues, the state is
`ConfigurationFailed` when the alarm of every cluster concerned was taken by VSPC (the cluster alarm
already tells them, and VSPC raises no "Plugin state" alarm for that state), and `ConfiguredWithIssues`
otherwise. A failed backup on a cluster is told by the cluster alarm and the plugin pages, not by the
card.

## History and trends

Every read, by the job or by Refresh, adds one row to a plugin-local SQLite file, `kasten-history.db`,
in the plugin data folder (`src/Service/Kasten/ReadHistory.cs`). A row holds counts and stable names
only: the cluster id, the read time (UTC), the health state and its reasons, the failed, completed and
skipped counts of the run, backup and export actions in the window, the number of policies and of paused
policies, the Kasten version, and whether a part of the read had an error. It holds no token, no policy
or application name and no error text. A kind of action that could not be read has no count (not 0).

- **Retention**: `Kasten:HistoryDays`, 30 by default. The job deletes older rows after its reads. The
  value is used within 30 to 365 days (`KastenOptions.EffectiveHistoryDays`): a smaller value is raised
  to 30, so that the 30-day trend is never shorter than asked without saying so, and a larger one is cut
  to 365. The trend has no `availableDays` field: a cluster read for less than the period shows empty
  days (`reads` 0). A cluster removed from the plugin loses its rows at once, and the job also deletes
  the rows of any cluster that is no longer configured.
- **After a restart**: until the first read fills the cache, the overview shows the last recorded read of
  each cluster with its health, and marks it `fromHistory` (the page adds "from history" to Last read,
  and the time is the time of that read). Such a row never raises or resolves an alarm and never feeds the
  plugin card, which still sees a cluster that was not read as having no reasons. The details
  (`/status`) fall back the same way: the answer has `fromHistory` true, the recorded `health`,
  `checkedAt` and `k10Version`, and no `status`, because the history keeps counts only (no policy, profile
  or restore point list). The panel shows "from history" and a note. Without any recorded read, the
  details say "not read yet" as before. An edit of a cluster empties its cache entry, so until the next
  read the overview and the details show the last row recorded before the edit.
- **Outside the backup**: the file is not a plugin configuration part and not in the VSPC backup. A purge
  of the plugin data empties it, and the next reads fill it again. Trends start from nothing.
- **A history error never fails a read**: it is logged, the page shows the live read. The trend route
  is the one exception: it exists to return the history, so a history file that cannot be read gives a
  `503` in the VSPC error body (`PluginConnectionException`, per the SDK error table) and an error in the
  service log, not an empty trend and not an unclassified `500`.
- **Indexes**: the trend and the latest read use the index on cluster id and read time, and the prune uses
  the index on read time. A test reads `EXPLAIN QUERY PLAN` for each, so that a dropped index fails a
  test (the SDK "scale test" advice).

`GET /api/v1/kasten/clusters/{id}/history?days=7` (or `30`) gives the trend of the cluster over the last 7
or 30 UTC days, today included, one entry per day, oldest first:

| Field of a day | Meaning |
|---|---|
| `date` | The UTC day, `yyyy-MM-dd` |
| `reads` | Reads recorded that day (jobs and refreshes) |
| `worst` | The worst health of the day's reads (Healthy, Warning, Critical) |
| `failed`, `completed` | The highest count among the day's reads |

**Aggregation.** Each read counts the actions of a rolling window (24 hours by default,
`Kasten:ActionsWindowHours`), so the windows of two reads overlap and the counts of reads must not be
added. For a read, `failed` is the sum of the failed run, backup and export actions, and `completed`
the sum of the completed ones (`Complete` in Kasten). For a day, the service takes the highest of these
values among the day's reads: the busiest window of that day. A day with no read has `reads` 0 and no
other value. `successRate` is the sum of the daily `completed` divided by the sum of the daily
`completed` plus `failed`, from 0 to 1, and is absent when both are 0. It is an approximation: an action
that stays in the window across midnight can count in two days, and a day without a read counts nothing.
`Skipped` and `AttemptFailed` actions are not counted. `days` other than 7 or 30 gives `400`, an unknown
cluster `404`, both in the VSPC error body.
