# File Symbols

The types and members of the file you are editing, in one list that follows
the editor. After Source Insight's Symbol Window. It is the I of three keys in
a row:

| Key | Window | Lists |
| --- | --- | --- |
| Ctrl+U | Universal Symbols | every symbol in the solution ([universal-symbols.md](universal-symbols.md)) |
| Ctrl+I | File Symbols | symbols in the current file |
| Ctrl+O | Project Window | files in the solution ([project-window.md](project-window.md)) |

Command: `View.GipperFileSymbols` (View > Other Windows > Gipper File Symbols).
The shortcuts above are personal: `script/exp-keybindings.ps1` binds them in the
experimental instance from `GIPPER_EXP_KEYBINDINGS` in `.env.local`. Ctrl+I is
Incremental Search in the editor otherwise.

## Behavior

* **Docked and meant to stay open**, on the left (tabbed with the Toolbox at
  first; move it anywhere).
* **Follows the editor.** It lists the file in the editor you used last;
  moving to File Symbols itself does not change that. With the filter empty,
  the member the caret is in stays selected as you type and move. When you
  scroll the caret out of view, the member in the middle of the view is
  selected instead.
* **Unfiltered**, symbols are in file order, members indented under their
  types.
* **Filtering** works as in the other windows: hump matching on the name
  (`sc` finds `SendClicked`), every space-separated term must match, and later
  terms may match the detail instead (`text color` finds `TextColorProperty`;
  `onclick string` finds the overload taking a string). Matches rank by
  quality, then file order.
* **Enter** goes to the symbol and puts the keyboard back in the editor.
  **Ctrl+Enter** goes there and stays. **Esc** clears the filter, or returns to
  the editor when it is already empty. Leaving the window clears the filter.
* Each row shows Visual Studio's icon for the kind and access of the symbol,
  the name, then dimmed parameter types (methods), the type (properties,
  fields, events) or type parameters (generic types). The tooltip shows the
  full declaration.

## How it works

Symbols come from Roslyn, so C# and Visual Basic files are supported; other
files show "No symbols". `FileOutlineBuilder` walks the syntax tree once and
asks the semantic model what each node declares, so a single walk serves both
languages: types are listed and walked into, members are listed and not
walked into (method bodies are never visited), namespaces are walked through
without being listed. Only declarations are bound, not method bodies.

The list is rebuilt 300 ms after typing pauses, on a background thread. The
member under the caret is found in the latest list, with the caret position
translated back to the version of the file that list was built from.

Measured on MAUI's `Button.cs` (115 symbols, 23 KB): listed in 23 ms; filters
show at once.

## Later ideas

* Source Insight gave each window its own background color (purple for this
  one, green for the Project Window).
* Other languages through NavigateTo's current-document search.
