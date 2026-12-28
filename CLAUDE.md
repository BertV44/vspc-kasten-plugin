# CLAUDE.md

VSPC custom plugin that shows the state of several Kasten K10 clusters.
Administrators only, strictly read-only. Community project, not supported by Veeam.

## Conventions

- Everything in the repository is professional English. No em dashes.
- UI is English by default, French from the browser language.
- Use `oc`; public documentation also gives the `kubectl` equivalent.
- Never invent an endpoint, field, metric or gRPC message.
- Always separate what is tested from what is assumed.
- Targeted fixes rather than full rewrites.

## Rules

- No command that changes a cluster, a VSPC or a remote repository without
  explicit approval. This includes `git push`.
- Stop at the end of each step and wait for approval.
- `sdk-drop/` holds the proprietary SDK. Never commit it, the UI Kit or any
  certificate.

## Decisions

- License: Apache 2.0.
- First target: VSPC 9.3. VSPC 9.4 follows.
- SDK deviations: `docs/sdk-deviations.md`.
- SDK files are never committed. Build reads them from `sdk-drop/extracted`.
- Always label the plugin as a community plugin, not supported by Veeam.
- Pushing to the working branch and `main` is approved.
- VSPC access: REST API key and gRPC are both probed at step 2. Drop the key if gRPC is enough.
- Token lifetime 90 days and warning 14 days before, both configurable.
- Plugin ID `CD6578CDC57D4E27A4925ACDD8D763BF` (never change), port 33927.

## Steps

1. Plan (approved)
2. Hosting proof (built, awaiting a VSPC 9.3 test server)
3. Data proof
4. Backend
5. UI
6. Package and documentation

## Commands

```bash
(cd src/UI && npm ci && npm run check-types && npm test && npm run build)
dotnet test tests/Service.Tests
node packaging/build.mjs
```
