# User guide

The Kasten K10 plugin shows, in Veeam Service Provider Console, the state of the Kasten K10 clusters
that the provider operates. It reads the clusters and never changes them. Community plugin, not
supported by Veeam.

The pictures on this page are screenshots of VSPC 9.4 with the lab cluster oc01 (OpenShift 4.22,
Kasten 9.0.13).

## Who sees what

| Role | Clusters page and Home summary | Add, edit, remove | Details, refresh | Settings |
|---|---|---|---|---|
| Portal Administrator | Yes | Yes | Yes | Read and save |
| Portal Operator | Yes | No | Yes | Read only |
| Other roles (read-only operator, resellers, companies) | No | No | No | No |

Open the plugin from its card on the Plugins page of VSPC. The menu of the plugin has two pages:
Clusters and Settings.

The Home menu of the portal also has its own group, Kasten K10, at the bottom, with one entry, Summary. At the top, the
clusters to look at first (Critical, then Warning, each with its first reason), the failed actions of the
last 24 hours, and the number of clusters, tokens to renew, paused policies and licensed nodes in use. Below,
how many clusters are Healthy, Warning, Critical and Unknown, the license consumption, and a link that opens
the plugin.

![The summary in the Home menu](images/summary.png)

## The Clusters page

![The Clusters page](images/clusters.png)

One row per cluster, the worst health first:

| Column | Meaning |
|---|---|
| Health | Healthy, Warning, Critical, or Not read yet ([health rules](health-rules.md)) |
| Reasons | Why the cluster is not healthy |
| Kasten version | From the latest Kasten report of the cluster |
| Policies | The number of policies, and how many are paused |
| Nodes | Nodes counted by the Kasten license, against its limit, from the latest Kasten report (so up to a day old). Empty without a report, and on a row "from history" |
| Failed, Completed (24 h) | Run, backup and export actions of the last 24 hours |
| Token | Valid, expires soon (14 days) or expired, with the expiry date |
| Last read | When the plugin last read the cluster. Right after the service starts, the last recorded read, marked "from history", until the first new read |

Above the grid, a line adds the licensed nodes in use over every cluster, and says how many clusters have no
count. Only the counts are added: each Kasten license is separate, so the limits are not.

The plugin reads every cluster every 5 minutes, and the page updates itself every minute. **Refresh**
reads the selected cluster at once. The API address is a hidden column: show it with the column chooser.

## The details of a cluster

![The details panel](images/details.png)

Double-click a row, or select it and click **Details**. The panel shows:

- the reasons of the health, one message each;
- the address, the namespace, the token and the time of the last read (right after the service starts, the
  last recorded read, marked "from history", with a note: it has the health, the time and the Kasten version
  only, and the sections below appear after the first read or a **Refresh**);
- the Kasten version, the license and the compliance from the latest Kasten report;
- the actions of the last 24 hours by state, and the failed ones with their error;
- the policies with their frequency, validation and last run;
- the restore points per application namespace: the date of the newest one, whether it is recent or stale
  (older than 48 hours), how many there are and by which policies;
- the location and infrastructure profiles with their validation.

A part that could not be read says why (for example a missing permission), and the rest still shows.

### Trends

The **Trends** section at the bottom of the panel shows how the cluster did over the last **7 days** or
**30 days** (the tabs above the table). It is a table with one row per UTC day, newest first:

| Column | Meaning |
|---|---|
| Date | The UTC day |
| Reads | How many times the plugin read the cluster that day (every 5 minutes, and each Refresh) |
| Health | The worst health of the day |
| Failed (peak), Completed (peak) | The highest count of the 24 hour window among the reads of the day. Reads overlap, so the counts are not added |

The success rate over the period is completed divided by completed plus failed, from the daily peaks.
It is an approximation, and it is not shown when nothing was counted. A day without a read shows dashes.
If the history file cannot be read, the section shows a load error and the rest of the panel stays.
The history is kept 30 days by default (`Kasten:HistoryDays`, used within 30 to 365) in the plugin data folder, starts when the plugin first reads the cluster,
and is emptied by a purge of the plugin data and when the cluster is removed. The table uses no chart,
because no chart of the UI kit was checked on a VSPC page for a time series.

## Add, edit or remove a cluster

![The Add cluster dialog](images/add.png)

Portal Administrator only. Prepare the cluster first ([installation](installation.md#prepare-each-kasten-cluster)):
a read-only ServiceAccount, its token and the CA of the API server.

- **Name**: shown in the plugin.
- **API address**: `https://host:port` of the Kubernetes API, with no path.
- **Kasten namespace**: `kasten-io` unless Kasten runs elsewhere.
- **Token**: the token of the ServiceAccount `vspc-kasten-reader`. Never a personal or administrator
  token. Once saved it is never shown again; leave the field as it is to keep it.
- **CA certificate (PEM)**: the CA that signs the API server certificate. Leave it empty only when the
  VSPC server already trusts that certificate.
- **Company** (optional): the VSPC company that this cluster serves. The list is read by the plugin from
  VSPC (at most 500 companies, searchable). See [Link a cluster to a company](#link-a-cluster-to-a-company).

**Test** reads the Kasten policies of the cluster with the values in the dialog and shows the result in
the dialog: the cluster answered, or why not (token rejected, certificate not trusted, cluster not
reachable, ...). It saves nothing. When you edit a saved cluster and leave the token as it is, the test
uses the saved token, as long as the address and the CA are unchanged.

When you change the address or the CA, enter the token again: the plugin never sends a saved token to
another server or under another trust. **Remove** takes the cluster out of the plugin; nothing changes
on the cluster.

### Link a cluster to a company

A cluster can be linked to one VSPC company. The link has three effects, and no other:

- The alarms of the cluster (cluster health and, when on, per policy) are raised for that company, so
  that the administrators of the company see them in VSPC. Without a company they are the provider's.
- The audit events about the cluster (added, changed, removed) are filed under that company.
- Billing (off by default) counts the protected namespaces of the cluster for that company.

The plugin pages do not change for anyone: only Portal Administrators and Portal Operators see the
Clusters page, the details and the Settings, whatever the link. Company and reseller users get nothing
from the plugin. The Clusters page has a Company column, hidden by default (column chooser), and the
details panel shows the company.

A company that VSPC does not return is refused when you save. When VSPC has no answer, the dialog says that
the list could not be loaded and keeps the saved link as it is. A company that is deleted in VSPC after the
link is kept and shown as "Unknown company"; choose another or "No company" to change it. When you change
the company of a cluster, its raised alarms are resolved and raised again for the new company at the next read.

## Renew a token

The token lasts 90 days. The Token column and the plugin card warn 14 days before it expires. Create a
new token on the cluster, then **Edit** the cluster and paste it:

```bash
oc -n kasten-io create token vspc-kasten-reader --duration=2160h
```

```bash
kubectl -n kasten-io create token vspc-kasten-reader --duration=2160h
```

## Clusters with no token

After a restore from a configuration backup, the clusters are back without their tokens (a token is
never in a backup). Such a cluster shows the token as Missing, the health as Unknown and the reason "No
token saved", and the plugin card reports it. The plugin does not read it, and Refresh and Test are
refused until it has a token. Choose Edit, enter the token of the ServiceAccount, and Save.

## Settings

![The Settings page](images/settings.png)

The Settings page holds the **Summary e-mail**, the **policy alarms** (see Alarms) and **Billing**.

The **Summary e-mail** is off by default. When on, the plugin sends one
e-mail a day (07:00 UTC unless the service schedule is changed) to the portal administrators, through the
mail server of VSPC: the number of clusters per health state and a table of the clusters that need a
look, with the reasons and the token expiry. By default nothing is sent when every cluster is Healthy.
Nothing is sent either when VSPC has no mail server or sender set up. A Portal Operator sees the
settings and cannot change them.

**Billing** is off by default. When on, the plugin reports to VSPC, once a day, how many application
namespaces of the clusters linked to a company have a restore point that is not older than the limit
(48 hours by default), so that VSPC can put them on the company's invoice:

- One item, **Kasten protected namespaces**, under the category **Kasten K10 (community plugin)**, in units.
  VSPC bills the average of the daily values of the invoice period. How VSPC treats a day without a report
  in that average is not documented by the SDK (assumed left out, not verified on a VSPC server).
- The provider sets the price in the VSPC **subscription plans**; the item reaches an invoice only when
  the plan of the company prices it.
- One value per company and day, on the default location of the company. Clusters of the same company add
  up. The value is the state at 01:30 UTC (the daily job), and a later run on the same day replaces it.
- A company is left out for that day when one of its linked clusters has no complete recent read (not read
  in the last hour, restore points unreadable or cut), or when VSPC does not know its default location. The
  plugin logs which. A cluster without a company is never billed.
- The value is a snapshot at 01:30 UTC, not a full-day figure. After a restart of the plugin service around
  that time the plugin has not read the clusters yet, so every company is skipped that day and the day is
  lost: it is not billed and not retried, and never over-billed.
- Kasten's own namespace `kasten-io` is counted like any other namespace when it has a fresh restore point.
  Whether Kasten's disaster recovery restore points (policy `k10-disaster-recovery-policy`, seen on the test
  cluster) should count as a protected namespace is not verified: expect `kasten-io` in the count when
  that policy runs.
- Turning billing off stops the reports. The item stays registered in VSPC, so that the history and the
  prices already set are kept.

## Alarms

Each cluster has one alarm on the VSPC alarm tab, **Kasten cluster health**. It is raised as a warning
when the cluster is in Warning, as an error when it is Critical, with the reasons in its description,
and it resolves itself when the cluster is healthy again. Removing a cluster resolves its alarm. The
alarm follows the reads of the plugin: within 5 minutes, or at once with Refresh.

An application namespace whose newest restore point is older than 48 hours puts the cluster in Warning
(Application without a recent restore point). Only namespaces that already have a restore point are
checked: an application that was never backed up is not listed by Kasten for the plugin, so look at the
compliance counts of the report for those. A cluster whose ServiceAccount was created before 0.5.0 needs
`deploy/vspc-kasten-reader.yaml` applied again: until then the section says that the restore point right
is missing and the cluster shows Read incomplete.

With **Raise a VSPC alarm per policy** on (Settings, off by default), each policy whose last run failed
also gets its own alarm, **Kasten policy failed**, with the error of the run. It resolves itself when the
last run no longer fails, when the policy is paused or deleted, when the setting is turned off, and when
the cluster is removed. After a restart of the plugin service, alarms that were raised before it and whose
cause is gone must be resolved by hand in VSPC ([health rules](health-rules.md#alarm-per-failed-policy-opt-in)).

## The plugin card

The card on the Plugins page reports the plugin's own problems: no cluster configured, a cluster that
cannot be read, a token that is expired, rejected or expiring. When the cluster alarm already tells
these problems, the card shows Configuration failed without a second "Plugin state" alarm.

## What the plugin does not do

- It never starts, changes or deletes anything on a cluster: its ServiceAccount can only read.
- It sends e-mail only through the mail server of VSPC, and only the daily summary when a Portal
  Administrator turned it on. VSPC notifies about its alarms as configured in VSPC.
- It reads no Prometheus metrics. It reads the restore points only to summarize them per namespace, and sends no restore point to the browser.
