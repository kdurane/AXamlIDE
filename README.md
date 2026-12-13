# AXamlIDE

A desktop IDE for Avalonia and .NET, built with Avalonia. Runs on Linux, Windows and macOS.

## Live AXAML preview with click-to-code

![The AXAML previewer with an element selected](docs/images/preview.png)

- Live preview beside the code (or preview only). It updates as you type, and after every build.
- **Select an element**: click a control in the preview to jump to its XAML (Ctrl+click always works). The element under
  the caret is outlined in the preview, and Ctrl+Shift+C does it the other way round.
- The preview keeps its selected tab, scroll position and open expanders while you edit.
- Zoom (Fit to Width, Fit All, Ctrl+wheel), Light/Dark theme switch, grid lines.
- Restart Preview if the designer crashes, with an explanation of why it crashed.

Click-to-code needs Avalonia 12.2 or later and a Debug build.

## C# editor

![The C# editor](docs/images/csharp-editor.png)

- Completion, diagnostics, quick fixes, rename, go to definition and implementation, find references, through
  Microsoft's Roslyn language server
- CodeLens (references, and who last changed each member in Git), inlay hints, unused code faded out
- Highlights other uses of the symbol under the caret, Hierarchy panel, surround with, `///` doc comments
- Formats on `}` and `;`, format document, `.editorconfig` support
- Code analysis over the whole solution, with an option to find unused public and internal code

## AXAML editor

- Completion for elements, properties, bindings (paths, `RelativeSource`, `ElementName`) and resources
- Go to definition into Avalonia's own (decompiled) source, find a binding's uses from C#
- Colour swatches, and Format Document with the XAML Styler engine (your `Settings.XamlStyler` is used)
- Renaming a type also renames its uses in XAML

## The editor itself

The text editor is our own copy of [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) (itself a port of
SharpDevelop's AvalonEdit), kept in this repository and changed directly instead of worked around from outside. It
started from AvaloniaEdit 12.0.0 with the fixes AvaloniaEdit had merged but not released, and goes its own way from
there:

- CodeLens rows and a diff's gaps are space above or below a line, not part of it, so the caret, selection and
  current-line highlight stay on the code
- Multiple carets (Alt+click, Add Next Match), with their own selections
- Scroll past the last line by as many lines as you choose (or not at all)
- Find stays fast in big files: matches follow your edits and the search runs again when you pause, in the background
- Tabs line up to real tab stops, very long lines don't freeze it, and a set of crash and memory leak fixes

[Projects/AvaloniaEdit/UPSTREAM.md](Projects/AvaloniaEdit/UPSTREAM.md) lists every change from AvaloniaEdit.

## Everything else

- **Projects**: start window, new project and item templates, clone a repository, Solution Explorer with drag and
  drop, build, run, publish, NuGet package manager
- **Debugging**: breakpoints, conditions, tracepoints, stepping, Set Next Statement, locals, watch, call stack, inline
  values, data tips, collection table visualizer with export to Excel, step into decompiled framework code
- **Testing**: Test Explorer for xUnit, NUnit, MSTest and TUnit
- **Git**: status in the explorer, stage, commit, branches, stashes, conflicts, side-by-side diffs you can edit, history graph
- **Android**: pick a device and deploy with F5
- **Claude**: a Claude Code panel, and the IDE as an MCP server so Claude can use what the IDE knows: symbols,
  errors, the debugger, AXAML rendered as a picture, and even run your views headless and click through them
- **Navigation**: Search Everywhere (double Shift), go to file or symbol, find in files, bookmarks, pinned tabs,
  Back with a history drop-down
- **Look and feel**: 22 colour themes, Visual Studio or VS Code keymaps, dockable and floating panels, terminal,
  Markdown preview, image viewer

## Getting started

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download), `git`, and the Roslyn language server:

```
dotnet tool install --global roslyn-language-server --prerelease
git clone <this repository>
cd AXamlIDE
dotnet run
```

Tests: `dotnet test Projects/AXamlIDE.Tests`

The debuggers download themselves. Setup details, debugger notes and how the code is organised:
[docs/building.md](docs/building.md).

## Licence

AXamlIDE is under the [MIT licence](LICENSE). The third-party code it includes (the AvaloniaEdit editor, the AXAML
completion engine, XAML Styler), the font and the debugger keep their own licences: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
