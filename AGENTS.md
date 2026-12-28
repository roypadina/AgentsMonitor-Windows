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

A change to what the app decides, stores or says is done when both repos have it. The Mac repo is the source of the shared files (`shared.txt`): change them there, never inside the submodule. Order: 1. Mac commit. 2. Here: move the pin (`external/AgentsMonitor`), change the C# code, run the tests, push. A fix that starts here: push it, bring it to the Mac repo, then set `twin-seen` there. A change the other app does not need: move the pin or `twin-seen` and say why in the commit.

The `Twin` workflow is red when shared files have moved on. It keeps one issue labelled
`twin` with the Mac commits nobody has looked at. When Windows cannot follow at once,
note the gap in [Not on Windows](PORTING.md#not-on-windows).
