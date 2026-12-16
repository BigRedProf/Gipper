<#
===============================================================================
GIPPER VISUAL STUDIO HELPERS
===============================================================================

Gipper-specific helpers, dot-sourced by the scripts that need Visual Studio
(msbuild, launch, doctor). Kept separate from common.ps1 so that file stays a
plain copy of the shared BigRedProf utilities.

Gipper targets Visual Studio 2026 (major version 18) and later. Everything here
locates that installation through vswhere, so nothing hard-codes an edition
(Community/Professional/Enterprise) or an install path.
===============================================================================
#>

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Lowest Visual Studio major version Gipper supports. vswhere takes a version
# RANGE, and "[18.0," means 18.0 or newer with no upper bound.
$script:GipperVsVersionRange = '[18.0,'

# The extension's identity, from src/Gipper/source.extension.vsixmanifest. The
# uninstall step needs it; keep the two in sync if the manifest ever changes.
$script:GipperVsixId = 'e802ad4f-aad1-451f-b672-ec01f121113f'

# Registry root suffix of the experimental instance -- the sandboxed copy of
# Visual Studio that extensions are tested in, so a broken build cannot damage
# the everyday installation.
$script:GipperRootSuffix = 'Exp'

function Get-VsWherePath
{
	$path = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'

	if (-not (Test-Path -LiteralPath $path -PathType Leaf))
	{
		throw "vswhere.exe not found at '$path'. Install Visual Studio 2026 or later."
	}

	return $path
}

<#
The newest installed Visual Studio 2026+ that can build extensions, as an object
with InstallationPath, InstanceId and Version. Throws when there is none.
#>
function Get-GipperVisualStudio
{
	$vswhere = Get-VsWherePath

	$json = & $vswhere -latest -prerelease -version $script:GipperVsVersionRange `
		-requires Microsoft.Component.MSBuild -format json -utf8

	if ($LASTEXITCODE -ne 0)
	{
		throw "vswhere failed with exit code $LASTEXITCODE."
	}

	$instances = @($json | ConvertFrom-Json)

	if ($instances.Count -eq 0)
	{
		throw "No Visual Studio $($script:GipperVsVersionRange) installation with MSBuild was found."
	}

	$vs = $instances[0]

	return [pscustomobject]@{
		InstallationPath = $vs.installationPath
		InstanceId       = $vs.instanceId
		Version          = $vs.installationVersion
		DisplayName      = $vs.displayName
	}
}

function Get-GipperMSBuildPath
{
	param(
		[Parameter(Mandatory = $true)]
		$VisualStudio
	)

	$path = Join-Path $VisualStudio.InstallationPath 'MSBuild\Current\Bin\MSBuild.exe'

	if (-not (Test-Path -LiteralPath $path -PathType Leaf))
	{
		throw "MSBuild.exe not found at '$path'."
	}

	return $path
}

function Get-GipperIdePath
{
	param(
		[Parameter(Mandatory = $true)]
		$VisualStudio
	)

	return (Join-Path $VisualStudio.InstallationPath 'Common7\IDE')
}
