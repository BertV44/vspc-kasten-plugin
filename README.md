# vspc-kasten-plugin

Community plugin for Veeam Service Provider Console (VSPC) that shows the state of several Kasten K10
clusters. For the Portal Administrator and the Portal Operator of the provider, read-only.

**This is a community project. It is not an official Veeam product and is not covered by Veeam support.**

Author: Bertrand Castagnet ([BertV44](https://github.com/BertV44)).

![The Clusters page (mockup)](mockup/clusters.png)

*Mockup with illustrative data, not a screenshot of VSPC. More views in [mockup/](mockup/README.md).*

## What it does

- Keeps a list of Kasten K10 clusters, each with a read-only ServiceAccount token.
- Reads the state of each cluster through the Kubernetes API: policies, location and infrastructure
  profiles, latest Kasten report (version, licensing, compliance) and recent run, backup and export
  actions.
- Reads every cluster every 5 minutes and rates it Healthy, Warning or Critical, with the reasons.
- Warns before a token expires, and shows on the VSPC plugin card when a cluster cannot be read.
- Raises one VSPC alarm per cluster in Warning or Critical, and resolves it when the cluster recovers.
- One page in the portal: the clusters with their health, the details of each cluster, and the add,
  edit and remove dialogs for the Portal Administrator. English and French.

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
