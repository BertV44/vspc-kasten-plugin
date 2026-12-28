# Installation

**Not tested yet.** The steps below come from the SDK template guide. No VSPC server has loaded this
plugin so far.

1. Sign in to the VSPC portal as Portal Administrator.
2. Open **Configuration**, then **Catalog**.
3. Click **Upload Custom Plugin** and select the signed `.nupkg`.
4. Follow the progress in the notification bell.
5. Open the plugin from the catalog.

A self-signed certificate may be refused at upload. This is not verified.

## Hosting proof checklist

Record the result of each check, with the VSPC version.

| Check | Expected |
|---|---|
| Upload of the signed package | Installed without error |
| Plugin health in the portal | Healthy |
| Plugin page as Portal Administrator | Role displayed |
| Plugin page as Portal Operator | Role displayed |
| Plugin page as another role | No access |
| Diagnostics: identity source | `X-User-Uid header` or `Portal access token` |
| Diagnostics: gRPC and REST | Both answer with the same role |
| Log download from the portal | ZIP file |

**Security check, required.** Without signing in, send a request to
`/plugins/CD6578CDC57D4E27A4925ACDD8D763BF/api/v1/me` on the portal with a forged header
`X-User-Uid: <administrator UID>`. The answer must not be `200`. A `200` answer means the portal forwards
the client header and the plugin must not rely on it.

Service logs: `%ProgramData%\VspcKastenPlugin\logs`.
