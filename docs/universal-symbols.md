# Universal Symbols: design proposal

Status: proposed.

## Goal

Source Insight's **Browse Project Symbols** (F7) and its Project Symbol List:
every symbol in the project in one list, filtered as you type, with Enter going
straight to the definition. It should behave exactly like the Project Window
(one focus, hump matching, instant), with a symbol instead of a file per row.

It is the first of three keys in a row:

| Key | List | Source Insight equivalent |
| --- | --- | --- |
| Ctrl+U | Universal symbols: every symbol in the solution | Browse Project Symbols / Project Symbol List |
| Ctrl+I | Symbols in the current file | Symbol Window / Browse Local File Symbols |
| Ctrl+O | Files (the Project Window) | Project Window |

## What Visual Studio offers

Visual Studio's Go To All (Ctrl+T) is built on a public extension point,
NavigateTo (`INavigateToItemProviderFactory`), which every language plugs into.
For C# and VB the provider is Roslyn's, backed by its out-of-process symbol
index. A search returns items with name, kind (class, method, property, field,
...), language, a description (container, file, project), and `NavigateTo()`,
which opens the definition. The same API can restrict a search to the current
document, which serves Ctrl+I as well.

### Measured on .NET MAUI (Microsoft.Maui.sln, about 11,000 files)

| Search | Result |
| --- | --- |
| `ButtonHandler` | 56 symbols in 140 ms |
| `bu` | 2,601 symbols in 630 ms |
| `b` | 8,400 symbols in 2.5 s (25 s for the very first search, while the index warms up) |
| Every single letter and `_`, one after another | 71,700 distinct symbols in 75 s |

So the index is free, complete and correct, but asking it on every keystroke
would cost 0.1 to 2.5 seconds per keystroke, and it cannot list everything for
an empty filter. That is not Source Insight.

## Proposal

**Keep a local copy of the symbol list and match it ourselves**, exactly as the
Project Window does with files:

* After a solution loads, ask NavigateTo for each letter and `_` in the
  background, merging the results into one list (about 72,000 symbols for MAUI,
  75 seconds at low priority; seconds for small solutions). The window works
  while this runs, showing what has arrived so far.
* Filtering is local: Project Window's hump matching on the symbol name
  (`bh` and `butha` find `ButtonHandler`), background matching, latest keystroke
  wins, and the same fixed-row list. An empty filter lists every symbol.
* **Freshness.** NavigateTo has no change notifications, so, together:
  * While you type, a live NavigateTo search for the query runs alongside the
    local filter (debounced), and its results are merged in. A symbol you added
    a minute ago shows up as soon as you type its name.
  * When a document is saved, its symbols are fetched again (a current-document
    search, which is fast).
  * The whole list is rebuilt in the background when projects load or unload.
* **Rows.** Symbol name with matched characters in bold, a short kind marker
  (class, method, property, ...), then the container and file, dimmed.
* **Ranking.** Words skipped by the match, then types before members, then
  shorter names, then alphabetical.
* **Enter** goes to the definition and returns to the editor. Ctrl+Enter goes
  there and stays, as in the Project Window. Esc clears, or returns to the editor.

The local copy can be a little stale after edits (a definition that moved since
it was indexed may open a few lines off). The save refresh keeps that window
short.

## Decisions

* **Three windows**, one per key, each placed where it suits its use. Universal
  Symbols is a floating popup: it hides itself on Enter, on Esc and when it loses
  focus, like Source Insight's Browse Project Symbols dialog. Ctrl+Enter still
  goes to the symbol and stays.
* Symbols are listed from NavigateTo as proposed, with Visual Studio's own icon
  for each kind of symbol.

### Measured in the built window (MAUI, warm)

| | Result |
| --- | --- |
| Full listing | about 82,000 symbols in 80 s, shown as they arrive |
| Typing  | 8,800 matches, on screen in about 70 ms |
| Typing u, utton, h, `clicked button` | on screen in 25 to 70 ms |
| Empty filter | every symbol; the sorted list is kept, so reopening is instant |

A first listing right after the solution opens reports `SolutionLoading`
(Visual Studio's results were incomplete) and is retried a minute later, up to
three times. The status line's tooltip shows the listing time and any such
reason.

## Later

* **The I window** (symbols in the current file). NavigateTo can search just the
  current document. Source Insight's was docked left, always visible, and showed
  the member the caret was in, as you typed and scrolled.
* Source Insight gave each window its own background colour (purple for symbols
  in the file, green for the Project Window). Not planned yet.

## Shortcuts

Ctrl+U and Ctrl+I are already taken in the editor (Make Lowercase and
Incremental Search). Visual Studio gives editor-scope shortcuts priority over
global ones, so binding them for the experimental instance also has to take
them away from those editor commands. `script/exp-keybindings.ps1` binds one
command in several scopes:

    GIPPER_EXP_KEYBINDINGS=View.GipperProjectWindow=Global::Ctrl+O;View.GipperUniversalSymbols=Global::Ctrl+U|Text Editor::Ctrl+U