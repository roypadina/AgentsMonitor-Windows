# For coding agents

Agents Monitor for Windows is the C# and WPF twin of the Mac menu-bar app.
See [CONTRIBUTING.md](CONTRIBUTING.md) for setup and layout.

On Windows with the .NET 10 SDK and the submodules checked out, run:

```powershell
dotnet build
dotnet test --project tests/Core --no-build
dotnet test --project tests/Windows --no-build
dotnet run --project tests/Headless --no-build
```

Public repository: never a token, a real account name, an ntfy topic or a personal path, also not in tests and vectors.

A change to what the app decides, stores or says is done when both repos have it. The Mac repo is the source of the shared files (`shared.txt`): change them there, never inside the submodule. Order: 1. Mac commit. 2. Here: move the pin (`external/AgentsMonitor`), change the C# code, run the tests, push. A fix that starts here: push it, bring it to the Mac repo, then set `twin-seen` there. Every Mac change gets a line in [MAC-CHANGES.md](MAC-CHANGES.md) before the pin passes it: `to do`, `done` or `not for Windows`. The maintainer decides; ask, never answer for them. A change here that the Mac does not need: move `twin-seen` there and say why in the commit.

The `Twin` workflow is red when shared files have moved on or the pin has passed a change without an answer. Its run summary lists
the Mac changes that have no answer, and it opens one issue labelled `twin` when a change has waited for a day. When Windows cannot follow at once,
note the gap in [Not on Windows](PORTING.md#not-on-windows).
