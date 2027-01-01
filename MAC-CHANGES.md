# Changes in the Mac app, and what happens with them here

One line for each change in the [Mac app](https://github.com/roypadina/AgentsMonitor) since the first Windows version, and for each known gap.
The maintainer decides which changes come to Windows. The Twin workflow lists the changes that have no answer, and is red when the
pin `external/AgentsMonitor` has passed one. States: `to do`, `done` and the commit here, `not for Windows:` and the reason, `no answer yet`.

| What | Mac | Date | State |
|---|---|---|---|
| Profile folders inside WSL | – | 2026-12-28 | not for Windows: reading them would start Linux each time |
| Importing settings from before the Mac app's old name | – | 2026-12-28 | not for Windows: there was no Windows version under the old name |
| A check of a removed Gemini account is no usage check | `f34028b` | 2026-12-29 | done `e75b0c1` |
| A refused save of an own login is tried again at the end, an update waits until the login is saved | `a1e5cb8` | 2026-12-29 | done `0125d50` |
| Quit waits for a slow login renewal, lists the account of a login being saved and cleans up a browser sign-in | `4943c08` | 2026-12-29 | done `0125d50` |
| Version number, release texts and the test plan of 1.25.2 | `0498fb0`, `24b1c4a` | 2026-12-29 | not for Windows: the Mac app's own |
| A typed report (bug or feature request) is back after a quit, an update or a crash | `be81259` | 2026-12-29 | done `6601d20` |
| Export and import of the account list, with Undo Import; the sign-in sheet's words also fit a first sign-in | `4298c53` | 2026-12-30 | done `dd7db17` |
| The name column of the cards takes the room the bars can spare, a longer name is cut in the middle; the tray text starts with the app's name as the Mac's spoken label | `2305556` | 2026-12-30 | done `c26b55a` |
| Settings, API Keys: how new keys start (show, in Total, collapsed, menu bar), "1 new key, hidden", in the account file too | `35c9770`, `a206eed` | 2026-12-30 | done `eb22ba6` |
| Undo Import is offered only while something of the import is left to undo | `674b7c0` | 2026-12-30 | done `769538d` |
| A long account name leaves the reset times whole | `c93d58d` | 2026-12-30 | done `9479af4` |
| The command `agents-monitor` for the terminal, scripts and coding agents, with the same words, JSON and exit codes | `51f057b`, `c6d0ded`, `09bdbf2`, `1965aee` | 2026-12-30 | done `452f024` |
| The first-run window includes the switch for sharing anonymous usage data | `891ea1d` | 2026-12-30 | done `b264107` |
| Open editors keep what a command changed meanwhile, and a usage check no longer refuses a command in progress | `7e46546`, `274f65f`, `5d3d882` | 2026-12-30 | done `dbf8c2f` |
| A check interval imported by a command takes effect at once | `1eebc88` | 2026-12-30 | not for Windows: it does so already |
| Accounts added by a command import are checked at once | `5d3d882` | 2026-12-30 | done `b7e39af` |
| Settings, Accounts: Export and Import on a row of their own | `90e50e4` | 2026-12-30 | not for Windows: the buttons are laid out differently there |
| The anonymous usage data also says how new keys start and whether commands may change protected settings | `aae7425` | 2026-12-30 | to do |
| Tests of the test round | `f8ddbea`, `74acdba`, `bff6df0` | 2026-12-30 | not for Windows: tests of the Mac app's own code |
| Version number, release texts and the README of 1.26.0 | `aae7425`, `86e3070` | 2026-12-30 | not for Windows: the Mac app's own |
| Settings say when the pop-up about a new version comes (when it is out, once a week, never); a found version always shows in the menu and Settings, with the changes of every missed version; pop-ups can be moved and snoozed | `aacc1dc`, `9a96cd2`, `300c860` | 2026-12-31 | done `0b77bc1` |
| Version number, release texts and an older changelog cleaned up for 1.27.0 | `7c36345`, `3b88208`, `be208aa` | 2026-12-31 | not for Windows: the Mac app's own |
| Copy for Agent: a button on pop-up alerts that copies a prompt about the alert, for an agent session that is already running | `3194b58` | 2027-01-01 | done `86a0e5b` |
| Notification History: every alert with what happened to it, and its buttons | `de3bd83`, `0755f8a`, `dc56a76`, `0ccd5cb` | 2027-01-01 | done `f77ddc5` |
