# Changelog

All notable changes to Agents Monitor for Windows are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed

- Welcome keeps the usage data switch, **Done** and **Open Settings** in view on low screens, such as 1920x1080 at 125 %.
- Check boxes on the key pages save when a screen reader or another automation tool toggles them.

## [1.25.7] - 2026-12-30

The first public version, a beta. Agents Monitor shows the usage limits of your coding agents and what your API keys spend, by the clock on Windows, and warns you before you hit a limit. It works with the account list of Agents Monitor for the Mac.

### Added

- The tray icon shows how much is used. Its panel has a card per account with limits, reset times, pace and history.
- Accounts of Claude Code, Codex and Gemini, several of each. OpenRouter and Anthropic keys with their spend, and totals over the keys you choose.
- Alerts for limits and spend: Windows notifications, pop-ups with sound, or ntfy on your phone.
- The command `agents-monitor`, for the terminal, scripts and coding agents, with `--json`. Changes that matter are protected until you allow them, and no command shows a sign-in or a key.
- Export and import of the account list between Windows and Mac, with a preview and undo.
- A Welcome, a guide, bug reports without a GitHub account, and anonymous usage data that you can look at and turn off, from the Welcome on.
- A setup for one user without administrator rights, and signed updates. A new version that does not start is replaced by the one before.
