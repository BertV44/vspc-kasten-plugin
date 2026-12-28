# Development and packaging

The commands on this page were run on Linux (Ubuntu 24.04) with .NET SDK 10.0.116 and Node.js 22.24.0.
Windows has not been tested.

## Prerequisites

- .NET SDK 10
- Node.js 20.12.2 or later
- The VSPC SDK: download "SDK & Plugin examples" from <https://www.veeam.com/kb4311> and extract
  `Veeam.VSPC.Plugin.Template.zip` into `sdk-drop/extracted`.

`sdk-drop/` is ignored by Git. The build reads the `.proto` files and the UI packages from it.
The SDK is subject to Veeam's license terms. Never commit it.

## Build the UI

```bash
cd src/UI
npm ci
npm run check-types
npm test
npm run build
```

## Test the service

```bash
dotnet test tests/Service.Tests
```

The integration tests start the real service against a fake Plugin Registry, Users service and REST API.
They do not replace a test on a VSPC server.

## Build the package

```bash
node packaging/build.mjs
```

The package is written to `build/`. To sign it, set `VSPC_SIGN_CERT` to a `.p12` file and
`VSPC_SIGN_PASSWORD` to its password. `VSPC_SIGN_TIMESTAMPER` optionally sets a timestamp server.

A self-signed certificate for test servers:

```bash
openssl req -x509 -newkey rsa:3072 -sha256 -days 90 -keyout key.pem -out cert.pem \
  -subj "/CN=VSPC Kasten plugin TEST ONLY" \
  -addext "basicConstraints=critical,CA:FALSE" \
  -addext "keyUsage=critical,digitalSignature" \
  -addext "extendedKeyUsage=critical,codeSigning"
```

```bash
openssl pkcs12 -export -inkey key.pem -in cert.pem -out sign.p12
```

Keep the certificate and its password outside the repository.

## Translations

UI texts are in `src/UI/src/locales/`. `npm test` fails when a key or a variable differs between
`en.json` and `fr.json`.
