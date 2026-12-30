# Changelog

All notable changes to Agents Monitor for Windows are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- The Welcome includes the switch for sharing anonymous usage data.
- The command `agents-monitor`, for the terminal, scripts and coding agents: which account has room (`agents-monitor room`), status, history, alerts, keys, totals and spend rules, and changes to accounts and settings, with `--json`. The installed app puts it on your `PATH`. Alerts, sending and removals are protected until you allow commands to change them. Sign-ins and keys stay in the app, and no command shows them.
- Export and import the account list between Windows and Mac, with a preview, optional settings and undo.
- First version of Agents Monitor for Windows, a tray app that tracks coding-agent limits and API spend and sends alerts.
- A per-user Windows installer and in-app updates with automatic update settings.
- A Welcome Guide for first launch and an Agents Monitor Guide in Settings.
- In-app bug reports without a GitHub account. A report you typed and did not send is back after a quit, an update or a crash.
- Anonymous usage data with a switch in Settings and a view of the last report.
