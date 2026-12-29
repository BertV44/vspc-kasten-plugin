# Installation

**Not tested yet.** The steps below come from the SDK 9.4 template guide. No VSPC server has loaded this
plugin so far.

Requirements: VSPC 9.4.x. A package built on SDK 9.4 is refused or marked incompatible on another
VSPC version.

1. Sign in to the VSPC portal as Portal Administrator.
2. Open **Configuration**, then **Plugin Library > Catalog**.
3. Click **Upload Custom Plugin** and select the signed `.nupkg`.
4. Follow the progress in the notification bell.
5. Open the plugin from its card. According to the SDK guide, the card is the way in on 9.4: the
   portal adds no menu entry for `page-config.json`.

VSPC refuses unsigned packages by default and accepts self-signed signers by default, according to the
SDK guide. This is not verified.

## Prepare each Kasten cluster

Tested on OpenShift 4.22 with Kasten 9.0.13 (see [data sources](data-sources.md)). The plugin reads
the Kubernetes API of the cluster with a ServiceAccount that can only `get` and `list` the Kasten
policies, profiles, reports, RunActions, BackupActions and ExportActions. It has no access to Secrets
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

Only a Portal Administrator can add, change or remove a cluster; a Portal Operator can read them. There
is no page for it yet (step 5). The routes, below `/plugins/cd6578cd-c57d-4e27-a492-5acdd8d763bf` on
the portal:

| Route | Who | What |
|---|---|---|
| `GET /api/v1/kasten/clusters` | Administrator, Operator | The clusters, without tokens |
| `GET /api/v1/kasten/overview` | Administrator, Operator | Each cluster with its health from the last read ([health rules](health-rules.md)) |
| `GET /api/v1/kasten/clusters/{id}/status` | Administrator, Operator | The last read of a cluster, in detail |
| `POST /api/v1/kasten/clusters/{id}/refresh` | Administrator, Operator | Reads the cluster now. Changes nothing on the cluster |
| `POST /api/v1/kasten/clusters` | Administrator | Adds a cluster |
| `PUT /api/v1/kasten/clusters/{id}` | Administrator | Changes a cluster |
| `DELETE /api/v1/kasten/clusters/{id}` | Administrator | Removes a cluster from the plugin |

The body of `POST` and `PUT` is `{"name", "endpoint", "kastenNamespace", "token", "caCertificatePem"}`.

- `endpoint` is `https://host:port` with no path.
- `caCertificatePem` is optional. Without it, the server certificate must chain to the trust store of
  the VSPC server. With it, the certificate must chain to that CA and match the host name. Certificate
  validation is never turned off.
- The token is encrypted at rest and never returned. To change the address or the CA, send the token
  again.

What stays on the VSPC server after an uninstall that deletes the plugin data: the SDK purge empties the
`data` folder (clusters and tokens) but keeps `dpkeys` (the key ring) and `logs` under the plugin data
directory. Delete them by hand if needed.

The clusters are not part of the plugin configuration backup, because the archive would hold the tokens
in clear text. After a restore, enter the clusters again.

## Hosting proof checklist

Record the result of each check, with the VSPC version.

| Check | Expected |
|---|---|
| Upload of the signed package | Installed without error |
| Plugin card | Leaves "Connecting..." within a minute, no error |
| Plugin page as Portal Administrator | Role displayed |
| Plugin page as Portal Operator | Role displayed |
| Plugin page as a reseller administrator | No access (no menu entry, `403` from the service) |
| Plugin page as a company user | No access |
| Diagnostics: role over gRPC and over REST | Both show the same role |
| UI language | English, French when the browser or the portal is in French |
| Log download from the portal | ZIP file |

**Security check, required.** Without signing in, send a request to
`/plugins/cd6578cd-c57d-4e27-a492-5acdd8d763bf/api/v1/kasten/session` on the portal with a forged
header `X-User-Uid: <administrator UID>`. The answer must not be `200`.

Logs, according to the SDK guide: `PluginLibrary.log` (the plugin manager: refused installs, failed
registrations) and the service log in the folder that VSPC passes to the plugin in `VSPC_PLUGIN_LOGS`.
The default plugin data directory is `%ProgramData%\Veeam\Veeam Availability Console\Plugins\Kasten K10`.
