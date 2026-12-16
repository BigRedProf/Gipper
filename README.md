# Gipper

Handy features for Visual Studio 2026 and later, many of them inspired by the
old Source Insight editor.

## Features

* **Syntax styling** (C# and Visual Basic, via Roslyn): larger, bolder
  declarations for namespaces, types and members, plus styling for literals,
  comments and nested parentheses. An older text-based classifier covers C,
  TypeScript and JavaScript.
* **Commands** (View > Other Windows > Gipper ...; bind them to keys):
  Find, Find in Files, Replace, Replace in Files; Commands (run any VS command);
  Tool Windows; Version Control; Add File; Shell to / Explore the current file's
  or solution's directory; Run Solution; Tile Floating Tool Windows; Show
  Classifications.
* **Project Window** (View.GipperProjectWindow): every file in the solution or
  open folder, filtered as you type; see [docs/project-window.md](docs/project-window.md).
* **Universal Symbols** (View.GipperUniversalSymbols): every symbol in the
  solution, filtered as you type, Enter goes to its definition; see
  [docs/universal-symbols.md](docs/universal-symbols.md).
* **File Symbols** (View.GipperFileSymbols): the types and members of the file
  being edited, following the caret, filtered as you type; see
  [docs/file-symbols.md](docs/file-symbols.md).
* **Tool windows:** Open Files and File Navigator.

## Development

Use Windows, PowerShell 7 (`pwsh`), Task 3.38.0 or newer (`winget install
Task.Task`), and Visual Studio 2026 with the *Visual Studio extension
development* workload. Gipper builds with Visual Studio's own MSBuild (found
automatically), not `dotnet build`.

From a fresh shell at the repository root:

```powershell
task doctor
task launch
```

| Command | Purpose |
| --- | --- |
| `task --list` | List commands |
| `task build` | Restore, then build the extension and its .vsix |
| `task verify` | Canonical pre-merge check: a clean build plus the unit tests |
| `task test` | Run the unit tests in `tests/Gipper.Tests` |
| `task launch` | Build, install into the VS experimental instance and start it (like F5) |
| `task package` | Build Release and stage the .vsix under `artifacts/deploy/` |
| `task deploy` | Install the Release build into your everyday Visual Studio |
| `task clean` | Remove build outputs, packages and deployment backups |
| `task doctor` | Check Task, PowerShell and Visual Studio |

The **experimental instance** is a sandboxed copy of Visual Studio with its own
settings and extensions, so a broken build never affects your everyday Visual
Studio. Unit tests cover only logic without Visual Studio dependencies, so try
changes there.

## Deploying for daily use

Close every Visual Studio window, experimental instances included, then:

```powershell
task deploy
```

This builds Release, stages it in a new `artifacts/deploy/` directory, backs up
the installed Gipper to `artifacts/deploy-backups/`, and installs the new build.
It refuses to run while Visual Studio is open and never closes it for you.
Roll back with `pwsh -NoProfile -File script/deploy.ps1 -PackagePath
artifacts/deploy/<older>`; preview with `-WhatIf`.

See [script/README.md](script/README.md) for how the scripts work.
