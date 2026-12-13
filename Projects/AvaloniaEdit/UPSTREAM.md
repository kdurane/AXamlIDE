# Upstream

This folder and `../AvaloniaEdit.TextMate` are our own copy of AvaloniaEdit
(https://github.com/AvaloniaUI/AvaloniaEdit, MIT, see LICENSE), the text editor control under every code tab. It is
a port of SharpDevelop's AvalonEdit. We change it directly here instead of working around it from the app.

- Imported: 2026-12-13 from tag `12.0.0`, commit `86fdebec4cff7affb0e14c7885df71d28edce777` (2026-04-07), the
  latest release at the time. `src/AvaloniaEdit` -> `Projects/AvaloniaEdit`, `src/AvaloniaEdit.TextMate` ->
  `Projects/AvaloniaEdit.TextMate`. The demo and tests weren't copied.
- The assembly names stay `AvaloniaEdit` and `AvaloniaEdit.TextMate`, and the namespaces stay `AvaloniaEdit.*`, so
  `avares://AvaloniaEdit/...` URIs and the app's `using`s are unchanged.
- Local changes since the import:
  - The csproj files: one target (net11.0, like the app) instead of net8.0;net10.0; package versions written in
    (Avalonia 12.2.1, TextMateSharp 3.0.1, the app's) instead of upstream's central `Directory.Packages.props`. No
    strong-name signing, SourceLink or NuGet packaging.
  - Removed `Properties/InternalsVisibleTo.cs` from both (it named upstream's signed test assembly).
- Syncing with upstream: diff upstream's `src/AvaloniaEdit` and `src/AvaloniaEdit.TextMate` against the commit above
  and pick what we want; we don't track upstream closely. Update the list above with each change made here.
