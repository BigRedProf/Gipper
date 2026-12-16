<#
Run Visual Studio's MSBuild with the given arguments.

Gipper is a .NET Framework VSIX project, which `dotnet build` cannot build: the
VSSDK targets that produce the .vsix only run under the full MSBuild that ships
with Visual Studio. That MSBuild is not on PATH, so this wrapper finds it via
vswhere and forwards every argument unchanged.

	pwsh -File script/msbuild.ps1 src/Gipper.sln /t:Build /p:Configuration=Debug

Use MSBuild's /t: and /p: switch syntax: `pwsh -File` would split -t:Build into two arguments.
#>

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. "$PSScriptRoot\common.ps1"
. "$PSScriptRoot\visualstudio.ps1"

$vs = Get-GipperVisualStudio
$msbuild = Get-GipperMSBuildPath -VisualStudio $vs

Push-Location (Get-RepoRoot)
try
{
	Invoke-Checked -Command $msbuild -Arguments (@($args) + @('-nologo', '-verbosity:minimal'))
}
finally
{
	Pop-Location
}
