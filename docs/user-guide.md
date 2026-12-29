# User guide

The Kasten K10 plugin shows, in Veeam Service Provider Console, the state of the Kasten K10 clusters
that the provider operates. It reads the clusters and never changes them. Community plugin, not
supported by Veeam.

The pictures on this page come from the [mockup](../mockup/README.md): illustrative data, not
screenshots of VSPC.

## Who sees what

| Role | Clusters page and Home summary | Add, edit, remove | Details, refresh | Settings |
|---|---|---|---|---|
| Portal Administrator | Yes | Yes | Yes | Read and save |
| Portal Operator | Yes | No | Yes | Read only |
| Other roles (read-only operator, resellers, companies) | No | No | No | No |

Open the plugin from its card on the Plugins page of VSPC. The menu of the plugin has two pages:
Clusters and Settings.

The Home menu of the portal also has an entry, Kasten K10, in the Monitoring group. It shows how many
clusters are Healthy, Warning, Critical and Unknown, and a link that opens the plugin.

## The Clusters page

![The Clusters page](../mockup/clusters.png)

One row per cluster, the worst health first:

| Column | Meaning |
|---|---|
| Health | Healthy, Warning, Critical, or Not read yet ([health rules](health-rules.md)) |
| Reasons | Why the cluster is not healthy |
| Kasten version | From the latest Kasten report of the cluster |
| Policies | The number of policies, and how many are paused |
| Failed, Completed (24 h) | Run, backup and export actions of the last 24 hours |
| Token | Valid, expires soon (14 days) or expired, with the expiry date |
| Last read | When the plugin last read the cluster. Right after the service starts, the last recorded read, marked "from history", until the first new read |

The plugin reads every cluster every 5 minutes, and the page updates itself every minute. **Refresh**
reads the selected cluster at once. The API address is a hidden column: show it with the column chooser.

## The details of a cluster

![The details panel](../mockup/details.png)

Double-click a row, or select it and click **Details**. The panel shows:

- the reasons of the health, one message each;
- the address, the namespace, the token and the time of the last read;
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
The history is kept 30 days in the plugin data folder, starts when the plugin first reads the cluster,
and is emptied by a purge of the plugin data and when the cluster is removed. The table uses no chart,
because no chart of the UI kit was checked on a VSPC page for a time series.

## Add, edit or remove a cluster

![The Add cluster dialog](../mockup/add.png)

Portal Administrator only. Prepare the cluster first ([installation](installation.md#prepare-each-kasten-cluster)):
a read-only ServiceAccount, its token and the CA of the API server.

- **Name**: shown in the plugin.
- **API address**: `https://host:port` of the Kubernetes API, with no path.
- **Kasten namespace**: `kasten-io` unless Kasten runs elsewhere.
- **Token**: the token of the ServiceAccount `vspc-kasten-reader`. Never a personal or administrator
  token. Once saved it is never shown again; leave the field as it is to keep it.
- **CA certificate (PEM)**: the CA that signs the API server certificate. Leave it empty only when the
  VSPC server already trusts that certificate.

**Test** reads the Kasten policies of the cluster with the values in the dialog and shows the result in
the dialog: the cluster answered, or why not (token rejected, certificate not trusted, cluster not
reachable, ...). It saves nothing. When you edit a saved cluster and leave the token as it is, the test
uses the saved token, as long as the address and the CA are unchanged.

When you change the address or the CA, enter the token again: the plugin never sends a saved token to
another server or under another trust. **Remove** takes the cluster out of the plugin; nothing changes
on the cluster.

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

The Settings page holds the **Summary e-mail** and the **policy alarms** (see Alarms).

The **Summary e-mail** is off by default. When on, the plugin sends one
e-mail a day (07:00 UTC unless the service schedule is changed) to the portal administrators, through the
mail server of VSPC: the number of clusters per health state and a table of the clusters that need a
look, with the reasons and the token expiry. By default nothing is sent when every cluster is Healthy.
Nothing is sent either when VSPC has no mail server or sender set up. A Portal Operator sees the
settings and cannot change them.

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
