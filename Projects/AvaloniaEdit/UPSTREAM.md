# Upstream

This folder and `../AvaloniaEdit.TextMate` are our own copy of AvaloniaEdit
(https://github.com/AvaloniaUI/AvaloniaEdit, MIT, see LICENSE), the text editor control under every code tab. It is
a port of SharpDevelop's AvalonEdit. We change it directly here instead of working around it from the app.

- Imported: 2026-12-13 from tag `12.0.0`, commit `86fdebec4cff7affb0e14c7885df71d28edce777` (2026-04-07), the
  latest release at the time. `src/AvaloniaEdit` -> `Projects/AvaloniaEdit`, `src/AvaloniaEdit.TextMate` ->
  `Projects/AvaloniaEdit.TextMate`. The demo and tests weren't copied.
- The assembly names stay `AvaloniaEdit` and `AvaloniaEdit.TextMate`, and the namespaces stay `AvaloniaEdit.*`, so
  `avares://AvaloniaEdit/...` URIs and the app's `using`s are unchanged.
- Synced: 2026-12-13 with upstream master `9eeba9bd10ebfc96d1a20ec95f42789debf99e51` (2026-11-09), unreleased
  fixes since 12.0.0: tabs to the next tab stop (`TabElementGenerator`, `TabStop`), long lines capped
  (`LongLineEditProtection`), the TextEditor scroll methods implemented, `TextView.MinimumHorizontalExtent`, scroll
  offset sync, the drag-select freeze clamp, TextMate race and snapshot fixes, the completion list scrollbar, a
  stack overflow in a tiny editor, snippet insertion speed-ups. Not taken: the new translations (`SR.<culture>.resx`;
  our UI is English), the generic `Utils/ValueStringBuilder_1.cs` (unused, and it only compiles where upstream never
  builds), and upstream's build, packaging and test changes.
- Local changes since the import:
  - The csproj files: one target (net11.0, like the app) instead of net8.0;net10.0; package versions written in
    (Avalonia 12.2.1, TextMateSharp 3.0.1, the app's) instead of upstream's central `Directory.Packages.props`. No
    strong-name signing, SourceLink or NuGet packaging.
  - Removed `Properties/InternalsVisibleTo.cs` from both (it named upstream's signed test assembly).
  - Line bands (2026-12-13): `Rendering/LineBand.cs` (new: `LineBand`, `ILineBandProvider`) and
    `TextView.LineBandProviders`. A visual line gets space above and below its text (`VisualLine.Bands`,
    `SpaceAbove`, `SpaceBelow`, `TextTop`, set in `BuildVisualLine`), included in `Height`. Every
    `VisualYPosition`, `GetTextLineByVisualYPosition`, the text drawing (`VisualLineDrawingVisual.Render`) and inline
    object arranging start below `SpaceAbove`, so the caret, selection and hit-testing cover only the text.
    `TextView` shows the visible lines' band controls (`UpdateBandControls` at the end of measure,
    `ArrangeBandControls`). `CurrentLineHighlightRenderer` covers only the text.
  - `TextView.ArrangeOverride`: an inline object with a `TextBlock.BaselineOffset` is put on the text's baseline,
    not at the top of its row.
  - `TextView.RemoveInlineObjectRun`: clears the removed element's logical parent (upstream never did, so removed
    inline objects stayed in the logical tree and were never collected).
  - `VisualLine.TextView` is public (was internal), for band providers.
  - `VisualLine.LENGTH_LIMIT` is 10000 (upstream 3000): XAML path data often runs past 3000, and past the limit a
    line is collapsed and can't be edited.
  - `TextView` ignores `MakeVisible` while arranging (`_arranging`): upstream's clamp alone still loops at fractional
    widths. Replaces the app's old `IdeTextEditor`/`ClampedTextView`.
  - `TextEditor.ScrollToOffset(h, v)`: both offsets in one scroll change (replaces the app's `TextEditorScrolling`).
  - Removed upstream's scroll clamp in `TextView.MakeVisible`: it used the last measure's extent, so typing at the
    end of the longest line left the caret clipped (issue #545). `_arranging` covers the loop it was for.
  - Open upstream PRs taken (2026-12-13): #643 (drag below the document selects to the end of the last line), #632
    (no undo/redo when read-only), #625 (the original file state stays an undo boundary), #642 (current line and
    selection snapped to whole pixels), #622 (TextMate: no tokenize pass on a sideways scroll).
  - Open upstream issues fixed (2026-12-13): #640 (`FoldingMargin` releases replaced markers), #641 (only the left
    button unfolds a folded box or toggles a margin marker), #639 (`RoutedCommand` holds the focused element
    weakly), #628 (Ctrl+click extends from the clicked word; a word from a replaced document is ignored), #570
    (`BackgroundGeometryBuilder` draws nothing while the lines are invalid), #587 (`GenericLineTransformer` span
    length), #575 (`StringTextSource.LastIndexOf` with an empty range), #644 (no "No matches found" for an empty
    search).
  - Review fixes (2026-12-13): `SearchPanel` moves its results with each edit (`UpdateOffsets`) and searches again
    300 ms after typing stops, instead of searching the whole document on every edit (50-200 ms a keystroke in a
    20,000-line file with the panel open); `FoldingManager` uninstall stops following document edits.
  - `SearchPanel` match counter: a new search said "24 of 24" on the first match (it set the last index); it now
    counts the match selected, and keeps "n of m" when it searches again after an edit.
  - Tidy-ups (2026-12-13): `TextEditorOptions.ScrollBelowDocumentLines` (scroll a set number of lines past the
    end instead of a whole page); `SelectionLayer` draws a selected line break a space wide (replaces the app's
    `SelectionRenderer`); `CaretLayer.Show` restarts the blink only when the caret appears or moves (it ran on
    every redraw); `TextView.RenderBackground` no longer fills the whole view for each layer (only `TextView.Render`
    does, for hit-testing), so a caret blink repaints only the caret (issue #396); `SearchPanel` searches
    documents of 200k+ chars on a background thread from a snapshot (Find Next / Replace All wait for it).
  - Speed review (2026-12-24), measured headless on a 12,000-line C# file with the IDE's features on (typing went
    28 -> 15 ms a key, allocations 4.8 -> 1.1 MB; Enter 36 -> 15 ms; caret move 24 -> 11 ms):
    - `TextView.InvalidateLayer` repaints only that layer's control (the background: TextView itself). Upstream ran a
      whole measure pass ("I just haven't figured out how to do that, yet"), raising VisualLinesChanged each time.
      `Layer.KnownLayer` is `protected internal` for it.
    - `FoldingSection.OnSegmentChanged` redraws only a folded section: an expanded one redrew its whole range on
      every keystroke inside it (namespace, class, method: every line on screen).
    - `LineNumberMargin` keeps the FormattedText of the numbers it drew and reuses them (cleared when font, size or
      brush change); every redraw made one per visible line.
    - `CharRope.IndexOf(string)`: ordinal searches go through the rope in 64K chunks of a pooled buffer (overlapping
      by the search length less one) instead of copying the whole range into a string. Culture searches still copy.
    - `TextDocument.CopyTo(offset, char[], index, count)` (new): text into a buffer without a string.
    - `CSharpIndentationStrategy.IndentLine` saves the reformatter's state every 200 lines (`IndentationReformatter.State`,
      `Save`/`Restore`; `TextDocumentAccessor` can start at a line) and carries on from the nearest saved line above that
      no edit since has touched (`ITextSourceVersion.GetChangesTo`), instead of reading the file from the top on every
      Enter. `IndentLines` still reads from the top. `IndentationReformatter.Block` is internal (was private).
    - TextMate: `TextMateColoringTransformer.ModelTokensChanged` merges its posted redraws into one (an edit posted two,
      each a layout pass).
  - Tests: `Projects/AvaloniaEdit.Tests` (2026-12-24): seeded random edits checked against a plain string (text, lines
    with every kind of line break, undo/redo, anchors, segments, version changes), the rope search against
    string.IndexOf, and the indentation save points against reading from the top. No bugs turned up in the document
    model.
- Syncing with upstream: diff upstream's `src/AvaloniaEdit` and `src/AvaloniaEdit.TextMate` against the commit above
  and pick what we want; we don't track upstream closely. Update the list above with each change made here.
