# vspc-kasten-plugin

Community plugin for Veeam Service Provider Console (VSPC) that shows the state of several Kasten K10
clusters. For the Portal Administrator and the Portal Operator of the provider, read-only.

**This is a community project. It is not an official Veeam product and is not covered by Veeam support.**

Author: Bertrand Castagnet ([BertV44](https://github.com/BertV44)).

![The summary in the Home menu of VSPC](docs/images/summary.png)

*Screenshots of VSPC 9.4 with the lab cluster oc01 (OpenShift 4.22, Kasten 9.0.13). More in the
[user guide](docs/user-guide.md).*

| Clusters | Details of a cluster |
|---|---|
| ![The Clusters page](docs/images/clusters.png) | ![The details panel](docs/images/details.png) |

## What it does

- Keeps a list of Kasten K10 clusters, each with a read-only ServiceAccount token; a Test button checks
  a cluster before it is saved.
- Reads the state of each cluster through the Kubernetes API: policies, location and infrastructure
  profiles, latest Kasten report (version, licensing, compliance), recent run, backup and export
  actions, and the freshness of the restore points of each application namespace.
- Reads every cluster every 5 minutes and rates it Healthy, Warning or Critical, with the reasons;
  keeps a 30-day history with 7 and 30-day trends.
- Raises one VSPC alarm per cluster in Warning or Critical, and optionally one per failed policy;
  resolves them when the cluster recovers.
- Warns before a token expires, and shows on the VSPC plugin card when a cluster cannot be read.
- Clusters page, details panel and Settings page in the plugin, a summary in the portal's Home menu.
  English and French.
- Optional: a cluster can be linked to a VSPC company (alarms and audit under that company), a daily
  summary e-mail, and billing of the protected namespaces through VSPC subscription plans. E-mail and
  billing are off by default.
- The configuration backup carries the clusters without their tokens.

## Requirements

- VSPC 9.4 (plugin SDK 9.4.0.37477)
- Kasten K10 9.0 on Kubernetes or OpenShift

## Documentation

- [User guide](docs/user-guide.md)
- [Development and packaging](docs/development.md)
- [Installation](docs/installation.md)
- [Data sources](docs/data-sources.md)
- [Health rules](docs/health-rules.md)
- [SDK deviations](docs/sdk-deviations.md)
- [Changelog](CHANGELOG.md)

## License

Apache 2.0. The Veeam SDK and UI Kit used to build the plugin are not part of this repository and keep
their own license terms.
