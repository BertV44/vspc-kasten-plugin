# Installation

Requirements: VSPC 9.4.x. A package built on SDK 9.4 is refused or marked incompatible on another
VSPC version.

Build and sign the package ([development](development.md#build-the-package)).

1. Sign in to the VSPC portal as Portal Administrator.
2. Open **Configuration**, then **Plugin Library > Catalog**.
3. Click **Upload Custom Plugin** and select the signed `.nupkg`.
4. Follow the progress in the notification bell.
5. Open the plugin from its card: on 9.4 the portal adds no menu entry for `page-config.json`.

VSPC refuses unsigned packages by default and accepts self-signed signers by default.

## Prepare each Kasten cluster

Tested on OpenShift 4.22 with Kasten 9.0.13 (see [data sources](data-sources.md)). The plugin reads
the Kubernetes API of the cluster with a ServiceAccount that can only `get` and `list` the Kasten
policies, profiles, reports, RunActions, BackupActions, ExportActions and RestorePoints. It has no access to Secrets
and cannot start, change or delete anything. Do not reuse a Kasten role such as `k10-basic` or
`k10-admin`: they allow writes.

As a cluster administrator:

```bash
oc apply -f deploy/vspc-kasten-reader.yaml
oc -n kasten-io create token vspc-kasten-reader --duration=2160h > vspc-kasten-reader.token
```

With kubectl:

```bash
kubectl apply -f deploy/vspc-kasten-reader.yaml
kubectl -n kasten-io create token vspc-kasten-reader --duration=2160h > vspc-kasten-reader.token
```

If Kasten runs in another namespace, change the namespace of the ServiceAccount and of the
ClusterRoleBinding subject in the file first.

The token lasts 90 days (2160 hours); the plugin reads its expiry from the token and warns 14 days
before. On OpenShift 4.22 the full 90 days were granted. An API server with
`--service-account-max-token-expiration` set may grant less: the plugin shows the date it actually got.
Renewal is manual: create a new token and enter it in the plugin. A token already issued stays valid
until it expires; to revoke every token at once, delete and recreate the ServiceAccount.

The CA of the API server certificate, which the plugin needs when the certificate is signed by a private
CA (the OpenShift default):

```bash
oc get configmap kube-root-ca.crt -n kasten-io -o jsonpath='{.data.ca\.crt}' > api-ca.pem
```

With kubectl:

```bash
kubectl get configmap kube-root-ca.crt -n kasten-io -o jsonpath='{.data.ca\.crt}' > api-ca.pem
```

On the OpenShift 4.22 test cluster this bundle held six certificates, among them
`kube-apiserver-lb-signer`, which signs the external API address, and the plugin read the cluster with
the whole bundle (tested). On another distribution the bundle may not hold that CA. Before you trust the
file, check that the certificate the server presents chains to it:

```bash
openssl s_client -connect api.cluster.example:6443 -CAfile api-ca.pem -verify_return_error </dev/null
```

Then check the access with the token itself, read-only:

```bash
KUBE_SERVER=https://api.cluster.example:6443 KUBE_CA=api-ca.pem KUBE_TOKEN_FILE=vspc-kasten-reader.token sh scripts/verify-kasten-access.sh
```

Delete the token file once it is entered in the plugin.

## Add a cluster to the plugin

Open the plugin from its card. The Clusters page lists every cluster with its health; a double click,
or Details, opens the cluster: the reasons, the token, the latest Kasten report, the actions of the last
24 hours with their failures, the policies and the profiles. Refresh reads a cluster at once.

Only a Portal Administrator sees Add, Edit and Remove; a Portal Operator reads the clusters. In the Add
dialog, paste the token of the ServiceAccount and the CA file (`api-ca.pem`) prepared above.

The page calls these routes, below `/plugins/cd6578cd-c57d-4e27-a492-5acdd8d763bf` on the portal:

| Route | Who | What |
|---|---|---|
| `GET /api/v1/kasten/clusters` | Administrator, Operator | The clusters, without tokens |
| `GET /api/v1/kasten/overview` | Administrator, Operator | Each cluster with its health from the last read ([health rules](health-rules.md)) |
| `GET /api/v1/kasten/clusters/{id}/status` | Administrator, Operator | The last read of a cluster, in detail. Right after the service starts, the last recorded read (`fromHistory`, no details) until the first read |
| `GET /api/v1/kasten/clusters/{id}/history?days=7\|30` | Administrator, Operator | The daily trend of a cluster from the recorded reads ([health rules](health-rules.md#history-and-trends)). Reads no cluster |
| `POST /api/v1/kasten/clusters/{id}/refresh` | Administrator, Operator | Reads the cluster now. Changes nothing on the cluster |
| `POST /api/v1/kasten/clusters` | Administrator | Adds a cluster |
| `POST /api/v1/kasten/clusters/test` | Administrator | Tests the connection of the cluster dialog: lists the Kasten policies with the given address, token and CA. Stores and audits nothing |
| `PUT /api/v1/kasten/clusters/{id}` | Administrator | Changes a cluster |
| `DELETE /api/v1/kasten/clusters/{id}` | Administrator | Removes a cluster from the plugin |
| `GET /api/v1/kasten/companies` | Administrator | The VSPC companies a cluster can be linked to (uid and name, at most 500, `truncated`). Read by the service through the SDK facade `IVspcCompanies` with the plugin API key; the browser never calls the VSPC REST API |
| `GET /api/v1/kasten/settings` | Administrator, Operator | The plugin settings and the optional features that this version offers |
| `PUT /api/v1/kasten/settings` | Administrator | Saves the settings (a setting left out keeps its value). Audited with the fields that changed |

The body of `POST` and `PUT` is `{"name", "endpoint", "kastenNamespace", "token", "caCertificatePem", "companyUid"}`.

- `endpoint` is `https://host:port` with no path.
- `caCertificatePem` is optional. Without it, the server certificate must chain to the trust store of
  the VSPC server. With it, the certificate must chain to that CA and match the host name. Certificate
  validation is never turned off.
- The token is encrypted at rest and never returned. To change the address or the CA, send the token
  again.
- `companyUid` is optional (null: no company). A company that `IVspcCompanies` does not return is `400`;
  a VSPC that does not answer is `502`. The company a cluster is already linked to is accepted even when
  VSPC no longer returns it, so that the other fields can still be changed. A `PUT` without `companyUid`
  unlinks the cluster.

### The plugin API key

The service calls VSPC (the company list, the alarms' organizations, the billing service) with the plugin
API key. The manifest declares `serviceApiKeyObtainMethod` `autoGenerated` (`PluginApiKeyMethod` in
`Service.csproj`, the SDK default, written out): at install, VSPC creates a REST API key for the user who
installs the plugin, with that user's rights. Install the plugin as the account with the fewest rights that
does the job (the company list and billing need to read companies and locations). If the key is missing,
the company list answers `502` and the plugin log says `Missing API Key`; an administrator sets a key with
`POST /api/v3/plugins/{pluginId}/apikey` or reinstalls the plugin (SDK `platform/security.md`). Not
verified on a VSPC server.

The body of `POST .../clusters/test` is the same, plus an optional `id`, the saved cluster being edited.
The same rules as a save apply (a refused input is a `400` in the VSPC error body). With no `token` and
an `id`, the saved token is used, but only while the address and the CA are the saved ones; otherwise the
answer is `400` and asks for the token. The answer is `{"succeeded", "message", "error"}`: a cluster that
does not answer, rejects the token or fails the certificate check is `succeeded` false with the
`error` (`kind`, `httpStatus`), not an HTTP error. `message` follows the portal language and never holds
the token. A test reads the policies only, saves nothing and writes no audit event.

What stays on the VSPC server after an uninstall that deletes the plugin data: the SDK purge empties the
`data` folder (clusters, tokens and the read history) but keeps `dpkeys` (the key ring) and `logs` under the plugin data
directory. Delete them by hand if needed.

The read history (`kasten-history.db`, 30 days) is a SQLite file in the plugin data folder. It is not in
the plugin configuration backup, and a restore or a purge starts it again from nothing.

### Configuration backup

The manifest declares the configuration endpoint, which only the plugin manager calls (offline backup
and restore on the VSPC server). The archive has two parts: the settings (`settings-KastenSettings`, the
SDK part) and the clusters (`kasten-clusters`, the plugin's own part: id, name, address, namespace and CA).
The SDK part for connections is not registered, because its archive would hold every token in clear
text: the tokens are in no archive.

An import replaces the clusters with those of the archive, and is safe to run twice. A cluster that
the plugin already has keeps its token while its address and CA are the same as in the archive. Any
other restored cluster has no token: it shows the token as Missing and Unknown health, the plugin card
reports it (`kasten.token-missing`, Warning) and the job does not read it. Edit the cluster, enter a
token, and Save: the next read (or Refresh) gives its state. Not verified on a VSPC server.

## Settings, Home menu page and summary e-mail

- **Settings** (second entry of the plugin menu). A Portal Administrator turns the daily summary e-mail
  on and chooses whether it is sent only when a cluster is not healthy; a Portal Operator reads them.
  The page also holds the per-policy alarms and Billing
  toggles ([billing](user-guide.md#settings): off by default, the provider sets prices in the VSPC
  subscription plans). The billing job `BillingUsageJob` runs at 01:30 UTC every day (change it with
  `VspcPlugin:Jobs:BillingUsageJob:Cron`).
- **Home menu**. The portal lists a group, Kasten K10, at the bottom of its Home menu, with one entry,
  Summary, for the Portal Administrator and the Portal Operator. It opens the plugin's summary page in a
  frame: the clusters counted by health state, and a link that opens the plugin window. The entry comes from
  `layout-config/summary-page-config.json` (`pathFromRoot` `["", "home"]`, `pagePath` `kastenSummary`,
  `groupId` `KastenK10`) and is read when the portal starts and when the plugin list changes.
- **Summary e-mail**. Off by default. The job `SummaryEmailJob` runs at 07:00 UTC every day (change it with
  `VspcPlugin:Jobs:SummaryEmailJob:Cron`; a cron job that missed an occurrence while the service was down
  runs once at start). It asks VSPC whether e-mail can be sent (mail server, sender, notifications on), and
  otherwise sends nothing and logs it. The message goes to the portal administrators through the mail
  server of VSPC: a title, the number of clusters per health state, and a table with the cluster, its
  health, the reasons and the token expiry. With "only when a cluster is not healthy" the table lists those
  clusters, and no message is sent when every cluster is Healthy (Unknown counts as not healthy: a cluster
  not read yet, or with no token). The table is cut at the limit that VSPC reports, with a caption saying
  how many clusters are shown. The subject and the texts follow the portal language.

## Upgrade and uninstall

- **Upgrade to 0.5.0 or later**: apply `deploy/vspc-kasten-reader.yaml` again on every cluster (`oc apply -f` or
  `kubectl apply -f`) before or after the upgrade. It adds the right `get` and `list` on `restorepoints` (API
  group `apps.kio.kasten.io`) to the ClusterRole. The token does not change. Without the right, the cluster stays
  readable: the restore point section says the right is missing and the cluster shows Read incomplete
  (Warning). `scripts/verify-kasten-access.sh` checks the right.
- **Upgrade**: upload the new package the same way. VSPC installs it only when its version is higher
  than the installed one ([changelog](../CHANGELOG.md)). The clusters and their tokens stay in the
  plugin data folder, with the read history. After the service starts, every cluster shows its last
  recorded read marked "from history" (in the list and in the details) until the first read, 15 seconds later plus the time of the read
  (Not read yet when there is no history).
- **Uninstall** from the Plugin Library. With the
  data deleted, the SDK empties the `data` folder: the
  clusters, their tokens and the read history. The `dpkeys` and `logs` folders stay (see above). On each cluster, delete
  the ServiceAccount when it is no longer used:

```bash
oc delete -f deploy/vspc-kasten-reader.yaml
```

```bash
kubectl delete -f deploy/vspc-kasten-reader.yaml
```

## Checklist on a VSPC server

Record the result of each check, with the VSPC version.

| Check | Expected |
|---|---|
| Upload of the signed package | Installed without error |
| Plugin card, no cluster | Not configured: "No Kasten cluster is configured." |
| Clusters page as Portal Administrator | The page, the community notice, Add, Edit and Remove |
| Clusters page as Portal Operator | The page, Details and Refresh only |
| Clusters page as a reseller administrator | No access (no menu entry, `403` from the service) |
| Clusters page as a company user | No access |
| Add a cluster with its token and CA | Health "Not read yet", then a state within 5 minutes, or at once with Refresh |
| Edit with a new address and no token | Refused: "enter the token again" |
| Home menu as Portal Administrator and Portal Operator | A group Kasten K10 at the bottom with the entry Summary, the counts per health state, the link opens the plugin window |
| Home menu as another role | No entry |
| Settings page as Portal Administrator, then Operator | Toggles and Save, then the same toggles read-only with no Save |
| Summary e-mail on, a Critical cluster, `Cron` set to a near time | One e-mail to the portal administrators with the counts and the table |
| Summary e-mail on, only with problems, every cluster Healthy | No e-mail |
| Offline configuration backup, then restore on a clean plugin | The clusters are back with the token Missing, the plugin card names them, Edit with a token makes them readable |
| Test in the Add dialog, with a good token, then a wrong one | Green "answered" note, then a red note with the reason (token rejected, certificate not trusted, ...). Nothing is saved |
| Plugin card and alarm texts with the portal in French | French texts (not verified on a real VSPC, see `docs/sdk-deviations.md` item 21) |
| Details of a cluster | Report, actions, policies and profiles of the cluster |
| Plugin card with a cluster that cannot be read | Configuration failed, the cluster named, and its alarm |
| Alarm tab with a Critical cluster | Kasten cluster health, severity Error, object the cluster, reasons in the description |
| Refresh after the cluster is fixed, or Remove | The alarm is resolved |
| `GET /api/v1/kasten/session` (hosting check, see below) | The same role over gRPC and over REST |
| UI language | English, French when the browser or the portal is in French |
| Log download from the portal | ZIP file |

`GET /api/v1/kasten/session` is not used by the pages. It is the hosting check of the plugin: it answers with
the role of the caller as the SDK resolved it over gRPC, the user name, and the role read for the same user
over the VSPC REST API with the plugin API key (`rest.answered` false when REST did not answer). It reads and
changes nothing else, and is open to the Portal Administrator and the Portal Operator like the other routes.
Use it to check that the portal reaches the service and that both channels work, and for the security
check below.

**Security check, required.** Without signing in, send a request to
`/plugins/cd6578cd-c57d-4e27-a492-5acdd8d763bf/api/v1/kasten/session` on the portal with a forged
header `X-User-Uid: <administrator UID>`. The answer must not be `200`.

Logs, according to the SDK guide: `PluginLibrary.log` (the plugin manager: refused installs, failed
registrations) and the service log in the folder that VSPC passes to the plugin in `VSPC_PLUGIN_LOGS`.
The default plugin data directory is `%ProgramData%\Veeam\Veeam Availability Console\Plugins\Kasten K10`.
