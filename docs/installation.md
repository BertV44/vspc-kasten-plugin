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
