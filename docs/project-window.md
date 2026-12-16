# Project Window: design proposal

Status: agreed; being built.

## Goal

A docked, keyboard-first window for opening any file in the solution by typing a
few letters, in the spirit of Source Insight's Project Window. Files only;
symbols get their own window later.

## What already exists

The **Open Files** tool window (`src/Gipper/OpenFilesToolWindow/`) is an early
version of exactly this:

* It lists every file under the solution's directory (a disk walk on a
  background thread), kept current by a `FileSystemWatcher`.
* Excludes come from regexes in the `GIPPER_OPENFILES_EXCLUDES` environment
  variable, and the root can be overridden with `GIPPER_OPENFILES_ROOT`.
* The UI is `TrieControl<T>` from `ext/Company43.Common-SN.dll`: a text box plus
  a custom-drawn list that share focus, which is the interaction we want.
* Matching uses `Trie<T>`, which splits names at capitals, whitespace and common
  separators and matches word prefixes.

Its problems:

* No source for `TrieControl`/`Trie`, so its keyboard behavior cannot be tuned
  (the code even notes that Esc does not clear the filter).
* Hard-coded colors (dark green background) that ignore the Visual Studio theme.
* No default excludes: `bin/`, `obj/`, `.vs/`, `node_modules/` and `.git/` all
  show up unless you set the environment variable.
* WinForms inside a WPF IDE, and part of an old library pulling in AWS SDK and
  ASP.NET types.

The **File Navigator** window, despite its name, lists the members of the
current file (from the editor's navigation dropdown). It is a starting point for
the later Symbol Window, not this one.

## Proposal

Rebuild Open Files as **Project Window**, keeping its idea and replacing its
implementation.

### One focus, two jobs

The window has a filter line and a list, but only one keyboard focus:

| Keys | Go to |
| --- | --- |
| Letters, digits, punctuation, Space | Appended to the filter |
| Backspace / Ctrl+Backspace | Delete a character / a word from the filter |
| Up / Down | Move the selection one row |
| PgUp / PgDn | Move the selection one page |
| Ctrl+Home / Ctrl+End | First / last match |
| Enter | Open the selected file and return focus to the editor |
| Ctrl+Enter | Open the selected file and keep focus in Project Window |
| Esc | Clear the filter; if already empty, return focus to the editor |

There is no caret to move around in the filter; it is a typed query, not a text
field. A Gipper command ("Gipper Project Window") focuses the window with an
empty filter, so one keystroke from anywhere gets you there.

### Matching

Predictable rather than fuzzy:

* The query is split at spaces into terms; every term must match (AND).
* A term matches the start of a "word" in the file name, where words split at
  capitals, digits, `.`, `_`, `-` and spaces: `tagb` and `tag base` both find
  `GipperTaggerBase.cs`. A term containing `/` or `\` matches against the
  relative path instead, so `find/form` narrows to `Find/FindForm.cs`.
* Case-insensitive.
* Ranking: whole-name prefix first, then fewer words skipped, then shorter
  paths, then alphabetical.
* Matched characters are highlighted.

### What is listed

Exactly the files that belong to the solution: every file item in every loaded
project, plus solution items, read from Visual Studio's own project hierarchy
(`IVsSolution` / `IVsHierarchy`). For SDK-style projects that includes
wildcard-included files, because the hierarchy shows the evaluated items.
Folders, references and other virtual nodes are skipped, as are paths that are
not files on disk. Build output never appears because it is not part of any
project.

The list is rebuilt (debounced) when the solution opens or closes, when projects
load or unload, and when files are added, removed or renamed through Visual
Studio, and it is refreshed whenever the window is activated. Walking the
hierarchy needs the UI thread, so it runs in slices that yield between batches.

### Look

Each row: file name, then its directory relative to the solution in a dimmer
color. Visual Studio theme colors and the environment font, so it matches the
IDE in light and dark themes.

### Implementation

* WPF user control (Visual Studio's own UI technology), with source in this repo,
  replacing `TrieControl`. Matching and indexing are plain classes with no VS
  dependencies, so they can get unit tests (Gipper's first).
* A new tool window and command; the old Open Files window is removed once the
  new one is in daily use.

## Decisions

1. Named **Project Window**, as in Source Insight.
2. Lists **files that belong to the solution** (not a disk walk or `git ls-files`).
3. Nothing else from Source Insight for now. Idea for later: show recently
   opened files first when the filter is empty.
