# vspc-kasten-plugin

Community plugin for Veeam Service Provider Console (VSPC) that shows the state of several Kasten K10
clusters. Administrators only, read-only.

**This is a community project. It is not an official Veeam product and is not covered by Veeam support.**

## Status

Early development. Target: VSPC 9.4 (plugin SDK 9.4.0.37477). The current build is a hosting proof: it
registers with VSPC and displays the role of the portal user. It does not read any Kasten cluster yet.
**It has not been tested on a VSPC server.**

## Documentation

- [Development and packaging](docs/development.md)
- [Installation](docs/installation.md)
- [SDK deviations](docs/sdk-deviations.md)

## License

Apache 2.0. The Veeam SDK and UI Kit used to build the plugin are not part of this repository and keep
their own license terms.
