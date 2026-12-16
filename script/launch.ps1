<#
Install the freshly built Gipper.vsix into the Visual Studio EXPERIMENTAL
instance and launch it -- the command-line equivalent of pressing F5 in Visual
Studio. Task runs `build` first, so the .vsix is always current.

Steps, and why each one is needed:

  1. Close any running experimental instance. VSIXInstaller cannot replace an
     extension that a running Visual Studio has loaded.
  2. Uninstall the previous Gipper. The version number in the manifest does not
     change between builds, and VSIXInstaller refuses to install a version that
     is already installed.
  3. Install the new .vsix into the experimental instance only.
  4. Run `devenv /updateconfiguration`. THIS STEP IS ESSENTIAL: without it Visual
     Studio keeps using its cached list of extension components (the MEF cache),
     never loads the new build, and Gipper silently does nothing -- no styling,
     no menu commands. F5 inside Visual Studio does this for you; a manual
     install does not.
  5. Launch the experimental instance with Gipper's own solution open, so there
     is C# on screen to check the syntax styling against.
  6. Apply personal shortcuts from GIPPER_EXP_KEYBINDINGS, if set (see
     exp-keybindings.ps1).

	pwsh -File script/launch.ps1 [-Configuration Debug] [-Path <file-or-solution>]
#>

param(
	[string] $Configuration = 'Debug',

	# What to open in the experimental instance. Defaults to Gipper's solution.
	[string] $Path
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. "$PSScriptRoot\common.ps1"
. "$PSScriptRoot\visualstudio.ps1"

$repoRoot = Get-RepoRoot
$vs = Get-GipperVisualStudio
$ide = Get-GipperIdePath -VisualStudio $vs
$devenv = Join-Path $ide 'devenv.exe'
$vsixInstaller = Join-Path $ide 'VSIXInstaller.exe'
$vsix = Join-Path $repoRoot "src\Gipper\bin\$Configuration\net472\Gipper.vsix"

if (-not $Path)
{
	$Path = Join-Path $repoRoot 'src\Gipper.sln'
}

if (-not (Test-Path -LiteralPath $vsix -PathType Leaf))
{
	throw "No .vsix at '$vsix'. Run 'task build' first."
}

Write-Host "[launch] $($vs.DisplayName) $($vs.Version) (instance $($vs.InstanceId))"

# --- 1. Close running experimental instances --------------------------------
# Only devenv processes started with /rootsuffix Exp are touched; the everyday
# Visual Studio is left alone. CloseMainWindow is a polite close, the same as
# clicking X, so Visual Studio still offers to save unsaved work.
Write-Step "Closing any running experimental instance"

$experimental = @(
	Get-CimInstance Win32_Process -Filter "Name = 'devenv.exe'" |
		Where-Object { $_.CommandLine -match "/rootsuffix\s+$($script:GipperRootSuffix)\b" }
)

foreach ($instance in $experimental)
{
	$process = Get-Process -Id $instance.ProcessId -ErrorAction SilentlyContinue
	if (-not $process)
	{
		continue
	}

	# A HUNG experimental instance (e.g. a deadlocked build of Gipper) can never
	# process the close request, so it is killed instead. It is a sandbox; the only
	# thing lost is whatever state the hang already made unreachable.
	if (-not $process.Responding)
	{
		Write-Host "  devenv $($process.Id) is not responding; killing it"
		$process.Kill()
		$null = $process.WaitForExit(30000)
		continue
	}

	Write-Host "  closing devenv $($process.Id)"
	$null = $process.CloseMainWindow()

	if (-not $process.WaitForExit(60000))
	{
		throw "Experimental instance (pid $($process.Id)) did not close within 60 seconds. Close it yourself (it may be asking to save files) and run again."
	}
}

# --- 2. Uninstall the previous build ----------------------------------------
# Exit code is ignored on purpose: uninstalling something that is not
# installed is an error to VSIXInstaller, and that is fine here.
Write-Step "Uninstalling previous Gipper from the experimental instance"

$uninstall = Start-Process -FilePath $vsixInstaller -Wait -PassThru -ArgumentList @(
	'/quiet', "/instanceIds:$($vs.InstanceId)", "/rootSuffix:$($script:GipperRootSuffix)",
	"/u:$($script:GipperVsixId)"
)
Write-Host "  VSIXInstaller exit code $($uninstall.ExitCode)"

# --- 3. Install the new build -----------------------------------------------
Write-Step "Installing $vsix"

$install = Start-Process -FilePath $vsixInstaller -Wait -PassThru -ArgumentList @(
	'/quiet', "/instanceIds:$($vs.InstanceId)", "/rootSuffix:$($script:GipperRootSuffix)",
	"`"$vsix`""
)

if ($install.ExitCode -ne 0)
{
	throw "VSIXInstaller failed with exit code $($install.ExitCode). Its log is in $env:TEMP (dd_VSIXInstaller_*.log)."
}

# --- 4. Rebuild Visual Studio's extension caches ----------------------------
Write-Step "Refreshing the experimental instance's extension caches"

$update = Start-Process -FilePath $devenv -Wait -PassThru -ArgumentList @(
	'/rootsuffix', $script:GipperRootSuffix, '/updateconfiguration'
)

if ($update.ExitCode -ne 0)
{
	throw "devenv /updateconfiguration failed with exit code $($update.ExitCode)."
}

# --- 5. Launch --------------------------------------------------------------
Write-Step "Launching the experimental instance"

$launched = Start-Process -FilePath $devenv -PassThru -ArgumentList @(
	'/rootsuffix', $script:GipperRootSuffix, "`"$Path`""
)

Write-Host ""
Write-Host "[launch] OK: experimental instance running (pid $($launched.Id)) with $Path"

# --- 6. Personal shortcuts --------------------------------------------------
if ($env:GIPPER_EXP_KEYBINDINGS)
{
	Write-Step "Applying GIPPER_EXP_KEYBINDINGS"
	& "$PSScriptRoot\exp-keybindings.ps1" -ProcessId $launched.Id
}
