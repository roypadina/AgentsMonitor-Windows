# Changelog

All notable changes to Agents Monitor for Windows are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.28.0] - 2027-01-06

### Added

- Choose when a pop-up tells you about a new version: when it is out, once a week or never. The tray menu and Settings always show it, with the changes of every version you missed.
- Drag alert pop-ups to move them, or snooze an alert for 15 minutes, an hour, or four hours.
- **Copy for Agent** on pop-up alerts copies the alert and read-only commands for an agent session you already have open.
- **Notification History** (Ctrl+H) shows which alerts appeared, were snoozed or closed, or were sent to your phone. It stays on this PC for 7 days by default.

### Fixed

- Saving a spend alert keeps changes a command made to parts you left alone. The alert type, unit and amount stay together.
- Confirming an unchanged OpenRouter key name keeps a command's rename.
- Confirming an unchanged account name keeps a command's rename.
- A usage check can finish while a command runs without making it fail.
- Accounts added with `agents-monitor settings import` are checked at once.

## [1.25.8] - 2026-12-30

The first public version, a beta. Agents Monitor shows the usage limits of your coding agents and what your API keys spend, by the clock on Windows, and warns you before you hit a limit. It works with the account list of Agents Monitor for the Mac.

### Added

- The tray icon shows how much is used. Its panel has a card per account with limits, reset times, pace and history.
- Accounts of Claude Code, Codex and Gemini, several of each. OpenRouter and Anthropic keys with their spend, and totals over the keys you choose.
- Alerts for limits and spend: Windows notifications, pop-ups with sound, or ntfy on your phone.
- The command `agents-monitor`, for the terminal, scripts and coding agents, with `--json`. Changes that matter are protected until you allow them, and no command shows a sign-in or a key.
- Export and import of the account list between Windows and Mac, with a preview and undo.
- A Welcome, a guide, bug reports without a GitHub account, and anonymous usage data that you can look at and turn off, from the Welcome on.
- A setup for one user without administrator rights, and signed updates. A new version that does not start is replaced by the one before.
