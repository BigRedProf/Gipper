$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. "$PSScriptRoot\common.ps1"
. "$PSScriptRoot\visualstudio.ps1"

$requirements = @{}
$toolchainPath = Join-Path $PSScriptRoot "bootstrap\toolchain.env"
foreach ($line in [System.IO.File]::ReadAllLines($toolchainPath))
{
	if ([string]::IsNullOrWhiteSpace($line) -or $line.TrimStart().StartsWith("#"))
	{
		continue
	}

	$separatorIndex = $line.IndexOf('=')
	if ($separatorIndex -lt 1)
	{
		throw "Invalid toolchain requirement: $line"
	}

	$requirements[$line.Substring(0, $separatorIndex).Trim()] = $line.Substring($separatorIndex + 1).Trim()
}

$requiredTaskVersion = [version]$requirements["TASK_MIN_VERSION"]
$requiredPwshVersion = [version]$requirements["PWSH_MIN_VERSION"]

Write-Step "BigRedProf toolchain diagnostics"

$ok = $true

Write-Host ""
Write-Host "==============================================================="
Write-Host "                 BIGREDPROF DEVELOPMENT ENVIRONMENT"
Write-Host "==============================================================="
Write-Host (" Repository  : gipper")
Write-Host (" Machine     : " + [Environment]::MachineName)
Write-Host (" PowerShell  : " + $PSVersionTable.PSVersion + " (" + $PSVersionTable.PSEdition + ")")
Write-Host (" OS          : " + [System.Environment]::OSVersion.VersionString)

if ($PSVersionTable.PSVersion -lt $requiredPwshVersion)
{
	Write-Host "   -> PowerShell is older than required version $requiredPwshVersion."
	$ok = $false
}

# --- Visual Studio / MSBuild ------------------------------------------------
# Gipper is a .NET Framework VSIX project: it builds with Visual Studio's own
# MSBuild (not `dotnet build`), so a Visual Studio 2026+ install is the real
# toolchain requirement. There is no .NET SDK / global.json check for that reason.
try
{
	$vs = Get-GipperVisualStudio
	Write-Host (" VS          : " + $vs.DisplayName + " " + $vs.Version + " (instance " + $vs.InstanceId + ")")
	Write-Host (" MSBuild     : " + (Get-GipperMSBuildPath -VisualStudio $vs))

	$vsixInstaller = Join-Path (Get-GipperIdePath -VisualStudio $vs) 'VSIXInstaller.exe'
	if (-not (Test-Path -LiteralPath $vsixInstaller -PathType Leaf))
	{
		Write-Host "   -> VSIXInstaller.exe missing; 'task launch' cannot install the extension."
		$ok = $false
	}
}
catch
{
	Write-Host (" VS          : <missing> -- " + $_.Exception.Message)
	Write-Host "   -> Install Visual Studio 2026+ with the 'Visual Studio extension development' workload."
	$ok = $false
}

# --- Git --------------------------------------------------------------------
if (Test-CommandExists "git")
{
	Write-Host (" Git         : " + (& git --version).Trim())
}
else
{
	Write-Host " Git         : <missing>"
	$ok = $false
}

# --- Task -------------------------------------------------------------------
if (Test-CommandExists "task")
{
	$taskVersionRaw = (& task --version).Trim()
	Write-Host (" Task        : " + $taskVersionRaw + " (required >= $requiredTaskVersion)")

	$match = [regex]::Match($taskVersionRaw, '\d+\.\d+\.\d+')
	if (-not $match.Success -or [version]$match.Value -lt $requiredTaskVersion)
	{
		Write-Host "   -> Task is missing or older than required. Install with: winget install Task.Task"
		$ok = $false
	}
}
else
{
	Write-Host " Task        : <missing> -- install with: winget install Task.Task"
	$ok = $false
}

Write-Host "==============================================================="

# --- .env encoding ----------------------------------------------------------
# Only meaningful when doctor is run DIRECTLY (pwsh -File script/doctor.ps1):
# Task parses the dotenv files before running any task. See common.ps1.
if (-not (Test-DotEnvEncoding))
{
	$ok = $false
}

Write-Host ""

if (-not $ok)
{
	throw "Toolchain diagnostics failed. Resolve the items marked above."
}

Write-Host "[doctor] OK: toolchain looks healthy."
