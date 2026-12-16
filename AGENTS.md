# Agent and contributor instructions

Follow [CODING_GUIDELINES.md](CODING_GUIDELINES.md) for new code.
[REPO_CONVENTIONS.md](REPO_CONVENTIONS.md) is the shared Foundation snapshot;
the project-specific adaptations below take precedence. Most existing source
predates those guidelines: do not reformat unrelated code to match them.

## Commands

Use `task build` for the inner loop and `task verify` before completing a change.
Use `task launch` to try a change: it builds, installs into the Visual Studio
**experimental instance** (`devenv /rootsuffix Exp`) and starts it, closing (or,
if hung, killing) any running experimental instance first. The user then tests
there. `task package` prepares a Release .vsix locally; `task deploy` also
replaces the Gipper in the user's everyday Visual Studio. Run deploy only when
the user asks to update that installation. It refuses to run while any Visual
Studio is open and never closes Visual Studio. Use `task doctor` for toolchain
diagnostics and `task --list` for all commands. Task owns orchestration; keep
simple commands in Taskfile.yml and reserve `script/*.ps1` for multi-step work.

`task verify` is a clean build plus `task test`: xunit tests in
`tests/Gipper.Tests` (net8.0) for code that has no Visual Studio dependency,
such as Project Window matching, compiled in by linking the source files. Keep
such logic free of VS types so it stays testable. Neither verifies editor or UI
behavior; say what the user should check in the experimental instance.

## What this is

A Visual Studio 2026+ extension (VSIX), .NET Framework 4.7.2, in
`src/Gipper/Gipper.csproj` (SDK-style). The package class is an `AsyncPackage`
(`GipperPackage`, base `Package43`); commands are declared in
`GipperPackage.vsct`; syntax styling is a set of MEF editor components
(`Taggers/`, `GipperClassifier/`).

## Hard-won rules

* **Build with Visual Studio's MSBuild, never `dotnet build`.** The VSSDK targets
  that produce the .vsix only run under full MSBuild. `script/msbuild.ps1` finds
  it. In Taskfile.yml write MSBuild switches as `/t:` and `/p:`: `pwsh -File`
  splits `-t:Build` into two arguments.
* **Never block the UI thread in editor code.** Taggers and classifiers are
  called on the UI thread during layout. Waiting there on a Task (`.Wait()`,
  `.Result`, `GetAwaiter().GetResult()`) deadlocked Visual Studio, because Roslyn
  may need the UI thread to finish. Compute in the background and raise
  `TagsChanged`; see `Taggers/GipperTaggerBase.cs`. Keep analyzer warning
  VSTHRD002 enabled.
* **After installing a .vsix, run `devenv [/rootsuffix Exp] /updateconfiguration`.**
  Without it Visual Studio keeps its cached MEF catalog and silently never loads
  the new build: no styling, no commands. The launch and deploy scripts do this.
* **Any running devenv of the installation blocks VSIXInstaller,** the
  experimental instance included.
* **Visual Studio supplies Roslyn and its own APIs at runtime.** NuGet references
  to `Microsoft.VisualStudio.SDK` and `Microsoft.CodeAnalysis.*` are compile-time
  only (`ExcludeAssets="runtime"`); the .vsix must not contain those assemblies.
* VSTHRD010 is muted project-wide for now (see the comment in Gipper.csproj).
  New code that touches DTE or COM services should still call
  `ThreadHelper.ThrowIfNotOnUIThread()` or switch with
  `JoinableTaskFactory.SwitchToMainThreadAsync()`.

## Layout notes

* `ext/Company43.Common-SN.dll` is an old personal library with no source here;
  keep it until it is replaced.
* `src/Gipper/ComHackHack/TextManagerInternal.dll` is a hand-generated interop
  assembly working around a wrong signature in a VS interface; see its README.
* Some namespaces still read `Gipper._2015...`, a leftover from an older copy of
  the project. Rename them only as part of work in those files.

Use tabs in authored code, spaces in YAML. Keep local settings in ignored
`.env.local`; never commit credentials. Record build limitations and manual
checks in the final report.
