# Security policy

## Reporting a vulnerability

Please do not open a public issue for a vulnerability. Report it privately through GitHub:
on [github.com/hsu-aut/AMLOpcUa](https://github.com/hsu-aut/AMLOpcUa), **Security › Report a
vulnerability** (a private security advisory). Only the maintainers see it.

Say what is affected (plugin, `uaaml`, the core library; the plugin's version stands at the end of
**Settings ▾**), how to reproduce it, and what an attacker gains. A file that
shows it (a NodeSet, a document, a workbook) helps; leave out anything confidential of your plant.

The maintainers agree with you when a fix is published and name you in the changelog unless you
prefer not to be named.

## Supported versions

Fixes go into the newest release. Older versions are not patched; update through the PlugIn
Manager of the AutomationML Editor (nuget.org) or take the newest `uaaml`.

## Hardening

What the plugin opens, where it connects to and what an administrator should set:
[docs/security.md](docs/security.md).
