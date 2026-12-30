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
