# Security Policy

## Reporting a Vulnerability

Agents Monitor runs without an app sandbox. It reads local Claude Code and Codex sign-ins
on Windows and uses them to fetch usage. Please keep security reports private.

Use [GitHub private vulnerability reporting](https://github.com/roypadina/AgentsMonitor-Windows/security/advisories/new)
(**Security → Report a vulnerability**).

You'll get an acknowledgement within a few days. Once a fix is available it will be released
and the report disclosed, with credit unless you prefer otherwise.

## Scope

Relevant areas include reading local sign-in files, renewing Claude logins managed by the app,
and storing those logins, OpenRouter keys, the Anthropic Admin API key and optional ntfy secrets
in files encrypted for your Windows account. Usage requests to Claude and Codex, spend requests
to OpenRouter and the Anthropic Admin API, and optional [ntfy](https://ntfy.sh) pushes are also
in scope, as are installer and update behavior, in-app reports and anonymous usage data.
See [Privacy](README.md#privacy) for local files and data sent over the network.
