<#
Install the packaged Gipper.vsix into your EVERYDAY Visual Studio (not the
experimental instance). Same shape as SuperTaskbar's deploy step: check first,
back up what is being replaced, then change things, and never stop an app you
are using.

	task deploy                                              # package, then deploy
	pwsh -File script/deploy.ps1 -WhatIf                     # preview the latest package
	pwsh -File script/deploy.ps1 -PackagePath <older dir>    # roll back to an older package

Steps:
  1. Refuse to run while ANY Visual Studio from this installation is open,
     experimental instances included: VSIXInstaller treats every running devenv
     (and its helper processes) of the installation as blocking. This script
     never closes Visual Studio for you.
  2. Back up the currently installed Gipper extension folder to
     artifacts/deploy-backups/, for reference and manual recovery.
  3. Uninstall the previous Gipper, then install the package's .vsix. The manifest
     version does not change between builds, and VSIXInstaller refuses to
     install a version that is already installed.
  4. Run `devenv /updateconfiguration` so Visual Studio rebuilds its extension
     caches; without it Visual Studio can keep running the old build's cached
     components. This does not open a window.
#>

[CmdletBinding(SupportsShouldProcess)]
param(
	[string] $PackagePath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. "$PSScriptRoot\common.ps1"
. "$PSScriptRoot\visualstudio.ps1"

$repoRoot = Get-RepoRoot

if (-not $PackagePath)
{
	$latest = Join-Path $repoRoot 'artifacts\deploy\latest.txt'
	if (-not (Test-Path -LiteralPath $latest -PathType Leaf))
	{
		throw "No package found. Run 'task package' (or 'task deploy')."
	}
	$PackagePath = (Get-Content -LiteralPath $latest -Raw).Trim()
}

$PackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
$vsix = Join-Path $PackagePath 'Gipper.vsix'
if (-not (Test-Path -LiteralPath $vsix -PathType Leaf))
{
	throw "Incomplete package: Gipper.vsix is missing from $PackagePath. Run 'task package'."
}

$vs = Get-GipperVisualStudio
$ide = Get-GipperIdePath -VisualStudio $vs
$devenv = Join-Path $ide 'devenv.exe'
$vsixInstaller = Join-Path $ide 'VSIXInstaller.exe'

Write-Host "[deploy] $($vs.DisplayName) $($vs.Version) (instance $($vs.InstanceId))"
Write-Host "[deploy] Package: $vsix"

# --- 1. Visual Studio must be closed -----------------------------------------
# Every devenv of this installation blocks VSIXInstaller, the experimental
# instance included (its helper processes such as ServiceHub go away with it).
$running = @(
	Get-CimInstance Win32_Process -Filter "Name = 'devenv.exe'" |
		Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($vs.InstallationPath, [StringComparison]::OrdinalIgnoreCase) }
)

if ($running.Count -gt 0)
{
	$list = ($running | ForEach-Object {
		$kind = if ($_.CommandLine -match '/rootsuffix\s+Exp\b') { 'experimental instance' } else { 'Visual Studio' }
		"$kind (pid $($_.ProcessId))"
	}) -join ', '
	throw "Close every Visual Studio window first: $list. Nothing has been changed."
}

if (-not $PSCmdlet.ShouldProcess("$($vs.DisplayName) (instance $($vs.InstanceId))", "Replace the installed Gipper with $vsix"))
{
	return
}

# --- 2. Back up the installed extension --------------------------------------
# Per-user extensions live under %LOCALAPPDATA%\Microsoft\VisualStudio\<major>.0_<instance>\Extensions\<random>\.
$major = ([version]$vs.Version).Major
$extensionsRoot = Join-Path $env:LOCALAPPDATA "Microsoft\VisualStudio\$major.0_$($vs.InstanceId)\Extensions"
$installed = @(
	Get-ChildItem -LiteralPath $extensionsRoot -Directory -ErrorAction SilentlyContinue |
		Where-Object {
			$manifest = Join-Path $_.FullName 'extension.vsixmanifest'
			(Test-Path -LiteralPath $manifest) -and (Select-String -LiteralPath $manifest -Pattern $script:GipperVsixId -SimpleMatch -Quiet)
		}
)

if ($installed.Count -gt 0)
{
	$backupPath = Join-Path $repoRoot "artifacts\deploy-backups\$([DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss'))-$([guid]::NewGuid().ToString('N'))"
	Write-Step "Backing up installed Gipper to $backupPath"
	foreach ($folder in $installed)
	{
		Copy-Item -LiteralPath $folder.FullName -Destination (Join-Path $backupPath $folder.Name) -Recurse
	}
}
else
{
	Write-Host "  (no installed Gipper found; nothing to back up)"
}

# --- 3. Replace the extension ------------------------------------------------
if ($installed.Count -gt 0)
{
	Write-Step "Uninstalling previous Gipper"
	$uninstall = Start-Process -FilePath $vsixInstaller -Wait -PassThru -ArgumentList @(
		'/quiet', "/instanceIds:$($vs.InstanceId)", "/u:$($script:GipperVsixId)"
	)
	if ($uninstall.ExitCode -ne 0)
	{
		# Stop here rather than install over a half-removed extension.
		throw "Uninstalling the previous Gipper failed with exit code $($uninstall.ExitCode); the old build is still installed. Its log is in $env:TEMP (dd_VSIXInstaller_*.log). A common cause is a Visual Studio helper process still shutting down: wait a few seconds and retry."
	}
}

Write-Step "Installing $vsix"
$install = Start-Process -FilePath $vsixInstaller -Wait -PassThru -ArgumentList @(
	'/quiet', "/instanceIds:$($vs.InstanceId)", "`"$vsix`""
)
if ($install.ExitCode -ne 0)
{
	$hint = if ($installed.Count -gt 0) { " The previous Gipper was uninstalled, so Gipper is currently NOT installed; its files are backed up in $backupPath. Re-run with -PackagePath pointing at an older artifacts/deploy package to restore." } else { "" }
	throw "VSIXInstaller failed with exit code $($install.ExitCode). Its log is in $env:TEMP (dd_VSIXInstaller_*.log).$hint"
}

# --- 4. Rebuild Visual Studio's extension caches -----------------------------
Write-Step "Refreshing Visual Studio's extension caches"
$update = Start-Process -FilePath $devenv -Wait -PassThru -ArgumentList @('/updateconfiguration')
if ($update.ExitCode -ne 0)
{
	throw "devenv /updateconfiguration failed with exit code $($update.ExitCode). Gipper is installed; starting Visual Studio normally may still pick it up."
}

Write-Host ""
Write-Host "[deploy] OK: Gipper deployed to $($vs.DisplayName). Start Visual Studio when ready."
if ($installed.Count -gt 0)
{
	Write-Host "[deploy] Backup: $backupPath (task clean removes these backups)"
}
