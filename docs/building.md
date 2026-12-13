# Building and setup details

The README has the short version. This page has the details that used to sit there.

## Requirements

- [.NET 11 SDK](https://dotnet.microsoft.com/download). The IDE runs on .NET 11; the projects you open can target any
  .NET version the installed SDKs support (the SDK is picked the way `dotnet build` picks it: by `global.json`, else
  the newest).
- Roslyn language server, for C# features:
  `dotnet tool install --global roslyn-language-server --prerelease`.
  It's needed to build, too: `Projects/AXamlIDE.RoslynExtension` compiles against its assemblies. Without it the
  build warns, and solution-wide analysis uses Roslyn's slower `workspace/diagnostic` instead. After updating it,
  see [what to check](architecture.md#when-roslyn-language-server-updates).
  The server is built for .NET 10, but the IDE starts it on the newest runtime installed (`DOTNET_ROLL_FORWARD=
  LatestMajor`): the SDK's source generators (`[GeneratedRegex]`, `[JsonSerializable]`) are built for the SDK's own
  runtime, and on an older one they fail to load without a word, so their methods show up as errors (CS8795).
- `git` on `PATH`, for the Git features.
- Git credential manager, for cloning and pushing over HTTPS:
  `dotnet tool update -g git-credential-manager --version 3.0.1`

Optional environment variables (executable paths) are listed at the top of `Program.cs`.

## Debuggers

The debuggers need no install. Both are pinned to one version in `AXamlIDE.csproj` (`SharpDbgVersion`,
`NetCoreDbgVersion`) and don't update themselves: change the number and rebuild to update.

- **SharpDbg** is the main one. It has DebuggerDisplay and type proxies, takes lambdas and string interpolation in
  watches, and runs the program in the IDE's terminal so a console program can read input. It comes from NuGet with
  the normal restore and is copied to `sharpdbg/` beside the app. It runs on .NET 11, like the IDE, and needs a final
  (not preview) runtime. (Before 0.1.20 it failed Locals in async methods and lambdas, "Object is in a zombie state";
  if that comes back, stop inside an async method and check Locals.)
- **netcoredbg** is the fallback: it runs anywhere, but a console program can't read input. The Windows build is
  committed in `Projects/netcoredbg/`. On Linux and macOS the first build downloads the official release into `obj/`
  (set `NetCoreDbgDownload=false` to stop that and put your own copy in `Projects/netcoredbg/`).

Settings > Debugging > Debugger picks one. Automatic, the default, uses SharpDbg when it can run and netcoredbg
otherwise. If a stop can't read its locals, the IDE still shows the stop, the call stack and the source line.

To try SharpDbg on a preview runtime (for a SharpDbg update that needs one), start the IDE with
`AXAMLIDE_SHARPDBG_FX` set to that runtime's exact version (as `dotnet --list-runtimes` shows it), for example
`AXAMLIDE_SHARPDBG_FX=11.0.0-rc.3.26522.148 ./AXamlIDE`. Remove it once the final runtime is installed: it pins
SharpDbg to that one runtime, and it won't start once it's gone.

## Claude's tools

The IDE serves MCP on `http://localhost:47613/mcp`. The Claude panel uses it already; to use it from Claude Code in
a terminal: `claude mcp add --transport http axamlide http://localhost:47613/mcp`.

The UI tools (`ui_open`...) run the app on its own Avalonia version, so they need the Avalonia.Headless package in
that same version. They take it from the NuGet cache (`~/.nuget/packages`) when a restore has put it there; otherwise
they download it once from nuget.org into the user's local application data (`AXamlIDE.Packages`).

## Projects

| Project | |
|---|---|
| `AXamlIDE` | The app (Avalonia UI) |
| `Projects/AXamlIDE.Core` | Everything without a UI: language server client, debugger, workspace, NuGet, Git, AXAML completion and formatting |
| `Projects/AvaloniaEdit`, `Projects/AvaloniaEdit.TextMate` | Our own copy of the AvaloniaEdit text editor and its TextMate colouring, changed directly (see `UPSTREAM.md` there) |
| `Projects/AXamlIDE.msbuildhost` | MSBuild, run out of process |
| `Projects/AXamlIDE.PreviewHook` | Loaded into Avalonia's designer host: keeps the preview's tab and scroll position, and answers click-to-code |
| `Projects/AXamlIDE.RoslynExtension` | Our code inside the Roslyn language server (it loads the assembly): solution-wide analysis |
| `Projects/AXamlIDE.UiHost` | The `ui_*` tools' host: runs a view of the user's app headless (on the app's own Avalonia), out of process |
| `Projects/AXamlIDE.Tests` | xUnit tests for Core |

How the parts fit together: [architecture.md](architecture.md). What happens step by step for the main actions
(open, type, save, debug...): [flows.md](flows.md). The third-party APIs the code calls:
[api-glossary.md](api-glossary.md). The packages and included code, with their licences:
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
