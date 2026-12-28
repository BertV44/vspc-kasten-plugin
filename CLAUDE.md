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

## Steps

1. Plan (current, awaiting approval)
2. Hosting proof
3. Data proof
4. Backend
5. UI
6. Package and documentation

## Commands

None yet.
