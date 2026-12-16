# Script Directory

This directory contains only the genuinely complex, multi-step scripts for this
repository. The simple verbs (`restore`, `build`, `verify`, `clean`) are defined
directly in `Taskfile.yml`. Task is the orchestration layer.

## Scripts

| Script              | Invoked by                          | Purpose                                                                 |
| ------------------- | ----------------------------------- | ----------------------------------------------------------------------- |
| `common.ps1`        | (dot-sourced)                       | Shared BigRedProf helpers: `Write-Step`, `Invoke-Checked`, `Test-CommandExists`, `Get-RepoRoot`, `Test-DotEnvEncoding` |
| `visualstudio.ps1`  | (dot-sourced)                       | Gipper helpers: find Visual Studio 2026+ via vswhere, its MSBuild and IDE folder; the extension's VSIX id |
| `msbuild.ps1`       | `restore`, `build`, `clean`         | Runs Visual Studio's MSBuild (not on PATH) with the given arguments      |
| `launch.ps1`        | `task launch`                       | Installs the built .vsix into the experimental instance and starts it    |
| `package.ps1`       | `task package`                      | Builds Release and stages the .vsix in `artifacts/deploy/<unique>/`      |
| `deploy.ps1`        | `task deploy`                       | Installs the staged .vsix into your everyday Visual Studio (must be closed) |
| `doctor.ps1`        | `task doctor`                       | Toolchain diagnostics: Task, PowerShell, Visual Studio/MSBuild, `.env` encoding |
| `bootstrap/toolchain.env` | `doctor.ps1`                  | Minimum Task and PowerShell versions                                     |

## Why MSBuild and not `dotnet build`

Gipper is a .NET Framework Visual Studio extension. The VSSDK targets that
package it into a `.vsix` only run under the full MSBuild that ships inside
Visual Studio, so every build goes through `msbuild.ps1`.

## The experimental instance

`task launch` is the command-line equivalent of pressing F5 in Visual Studio. It
installs into the **experimental instance** (`devenv /rootsuffix Exp`), a
sandboxed copy of Visual Studio with its own settings and extensions, so a broken
build never affects the everyday Visual Studio.

The step that matters most is `devenv /rootsuffix Exp /updateconfiguration`
after installing. Without it Visual Studio keeps its cached list of extension
components, never loads the new build, and Gipper silently does nothing.

## Deploying for daily use

`task deploy` builds Release, stages it with `task package`, then installs it into
your everyday Visual Studio. It follows the same rules as SuperTaskbar's deploy:

* Checks before changing anything: it refuses to run while any Visual Studio of
  the installation is open, the experimental instance included (VSIXInstaller is
  blocked by all of them), and never closes Visual Studio for you.
* Backs up the installed Gipper extension folder to `artifacts/deploy-backups/`
  before replacing it.
* Leaves every staged package in `artifacts/deploy/`, so you can roll back with
  `pwsh -NoProfile -File script/deploy.ps1 -PackagePath artifacts/deploy/<older>`.
* Preview without changing anything: `pwsh -NoProfile -File script/deploy.ps1 -WhatIf`.

`task clean` removes packages and backups.
