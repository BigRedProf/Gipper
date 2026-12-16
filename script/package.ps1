<#
Build Gipper in Release and stage the .vsix under artifacts/deploy/<unique>/, for
`task deploy` to install. Same shape as SuperTaskbar's package step.

A unique directory per package means a deploy can never pick up a stale .vsix
from an earlier build, and older packages stay around for rolling back:

	pwsh -File script/deploy.ps1 -PackagePath artifacts/deploy/<older>
#>

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. "$PSScriptRoot\common.ps1"
. "$PSScriptRoot\visualstudio.ps1"

$repoRoot = Get-RepoRoot
$vs = Get-GipperVisualStudio
$msbuild = Get-GipperMSBuildPath -VisualStudio $vs

$packagePath = Join-Path $repoRoot "artifacts\deploy\$([guid]::NewGuid().ToString('N'))"

Push-Location $repoRoot
try
{
	# Always Release, whatever BRP_DOTNET_CONFIGURATION says: this is what you use every day.
	Write-Step "Building Release"
	Invoke-Checked -Command $msbuild -Arguments @(
		'src\Gipper.sln', '/t:Build', '/p:Configuration=Release', '-nologo', '-verbosity:minimal'
	)

	$vsix = Join-Path $repoRoot 'src\Gipper\bin\Release\net472\Gipper.vsix'
	if (-not (Test-Path -LiteralPath $vsix -PathType Leaf))
	{
		throw "Release build did not produce $vsix."
	}

	New-Item -ItemType Directory -Path $packagePath -Force | Out-Null
	Copy-Item -LiteralPath $vsix -Destination $packagePath

	# Only advertise the package once it is complete.
	Set-Content -LiteralPath (Join-Path $repoRoot 'artifacts\deploy\latest.txt') -Value $packagePath
	Write-Host ""
	Write-Host "[package] Deployment package: $packagePath"
}
finally
{
	Pop-Location
}
