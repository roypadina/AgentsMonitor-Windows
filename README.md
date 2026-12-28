# Agents Monitor for Windows

Agents Monitor is a Windows tray app that shows coding-agent usage limits and API spend and warns when they cross your thresholds.

No download yet. The first release is being prepared. Until then, build it yourself.
The program is unsigned and has been tested on Windows 11 x64.

[![License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![CI](https://github.com/roypadina/AgentsMonitor-Windows/actions/workflows/ci.yml/badge.svg)](https://github.com/roypadina/AgentsMonitor-Windows/actions/workflows/ci.yml)

## What it shows and does

- The tray icon shows a usage number and a colored mark per account. Click it to open the panel.
- Account cards show limits, reset times, pace and usage history. Claude cards also show extra usage when the provider reports it.
- OpenRouter shows per-key spend, caps and credit balance when available. Anthropic shows organization API spend by key. Settings lets you group keys from both into custom totals.
- Limit and spend alerts can use Windows notifications, on-screen pop-ups with sound, or optional [ntfy](https://ntfy.sh) pushes.
- Settings lets you choose which accounts appear in the tray and panel, change their order, and set **Start with Windows**. In the panel, use **Ctrl+R** to refresh, **Ctrl+,** for Settings, or **Ctrl+Q** to quit.

## Accounts

Open **Settings → Accounts** to manage usage accounts. The app looks for local Claude Code and
Codex sign-ins on first run. Use **+** to add an account or pick another profile folder.

- **Claude Code.** Follow a local profile whose sign-in Claude Code keeps up to date.
  Agents Monitor reads that sign-in and leaves renewal to Claude Code.
- **Claude with its own sign-in.** Choose **Claude Account… → Sign In…** to sign in through
  your browser using Claude Code. Agents Monitor saves and renews this login.
  **Claude Account from Another Computer…** accepts Claude credentials JSON. If both machines
  try to renew the same login, one can lose access and need to sign in again.
- **OpenAI / Codex.** Follow a local Codex profile signed in with ChatGPT. API-key-only
  profiles have no plan limits to show here. Agents Monitor leaves renewal to Codex.
- **Gemini / Antigravity.** Install Google's command-line tool with
  `winget install Google.AntigravityCLI`, sign in with `agy login`, then add **Gemini Account…**.
  This shows Antigravity limits. The Gemini app shows its own chat limits.

To track spend, add an OpenRouter management key or individual keys in **Settings → OpenRouter**,
or an Anthropic Admin API key in **Settings → Anthropic API**.

## Build and install

On a computer with the .NET 10 SDK and a shell that can run `build.sh`:

```sh
git clone --recurse-submodules https://github.com/roypadina/AgentsMonitor-Windows.git
cd AgentsMonitor-Windows
./build.sh ../agents-monitor-win-x64
```

The output is a self-contained Windows x64 build. Copy it and the `install` folder to your
Windows PC. From that `install` folder in Windows PowerShell, run:

```powershell
.\install.ps1 -From ..\agents-monitor-win-x64
```

The script installs for the current user and adds a Start menu entry. See the
[install guide](install/README.md) for PowerShell requirements, updating and removal.

## Differences from the Mac app

The Windows app has no in-app guide, What's New or Welcome window, support card, feedback form,
usage-data reporting or in-app updates. **Report a Bug…** opens the GitHub issues page.
Windows cannot use profile folders inside WSL or import settings from before the Mac app's old
name. See [Not on Windows](PORTING.md#not-on-windows) for the current list.

## Privacy

- **Local sign-ins.** The app reads Claude Code's `.credentials.json` and the account email
  from `.claude.json`, plus Codex's `auth.json` for ChatGPT profiles. It opens these files
  read-only. For Gemini it runs `agy usage --json` with the tool's auto-update disabled for
  that run. Google sign-in stays with the tool.
- **Servers.** Claude usage and Anthropic API spend requests go to `api.anthropic.com`.
  Claude logins managed by Agents Monitor are renewed at `platform.claude.com`.
  Codex usage requests go to `chatgpt.com` and OpenRouter requests go to `openrouter.ai`.
  When you enable ntfy, the app sends alert text and a short PC name to your configured
  server and topic, with an optional fallback.
- **Local files.** Under `%LOCALAPPDATA%\AgentsMonitor`, the app keeps settings and account
  details in `state.json`, alert state in `alerts.json`, usage and OpenRouter history in
  `history.jsonl` and `openrouter-history.jsonl`, and cached Claude usage replies in `cache`.
  The `log` folder holds diagnostics and ntfy delivery results. Deliveries to custom servers
  can include the topic name in the log.
- **Secrets.** The app uses Windows Data Protection API (DPAPI) to encrypt its own Claude
  logins, OpenRouter keys, Anthropic Admin API key, and optional ntfy token and fallback URL
  for your Windows account. The encrypted files are in the `secrets` folder under the same
  data directory. Other programs running as your Windows user can decrypt them.
- **Telemetry and updates.** The app sends no usage data about how you use it and does not
  check for updates.

## Source and history

The C# usage and alert logic is in `src/Core`, Windows integration is in `src/Platform`,
and the WPF app is in `src/App`. See [Contributing](CONTRIBUTING.md) for build and test commands.

The [Mac repo](https://github.com/roypadina/AgentsMonitor) is pinned as the
`external/AgentsMonitor` submodule and supplies the shared test vectors and fixtures.
This history came from the Mac repo's `windows/` folder. The last Mac commit that still
contained that folder is [`c91a64c`](https://github.com/roypadina/AgentsMonitor/tree/c91a64ca9a5271b9d03965906a1498c86a931e0a/windows).

Agents Monitor is an independent project with no affiliation, endorsement or sponsorship
from Anthropic, OpenAI, Google or OpenRouter. Product names belong to their respective owners.

## Support

[Support the project on Ko-fi](https://ko-fi.com/roypadina).

## License

[MIT](LICENSE).
