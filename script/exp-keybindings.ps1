<#
Apply personal keyboard shortcuts to the running Visual Studio EXPERIMENTAL
instance, through its automation object (DTE). Never touches your everyday
Visual Studio: the instance is found by process id.

Shortcuts come from -Bindings or, by default, GIPPER_EXP_KEYBINDINGS (keep it in
the ignored .env.local). The format is Command=Scope::Keys, separated by ';',
with '|' between several shortcuts for one command:

	GIPPER_EXP_KEYBINDINGS=View.GipperProjectWindow=Global::Ctrl+O;View.GipperUniversalSymbols=Global::Ctrl+U|Text Editor::Ctrl+U;View.GipperFileSymbols=Global::Ctrl+I|Text Editor::Ctrl+I

Visual Studio prefers a shortcut in the editor's own scope over a global one, so
taking over a key the editor uses (Ctrl+U is Make Lowercase there) needs the
Text Editor binding as well.

A shortcut a command already has is left alone, so this is cheap to rerun;
`task launch` runs it after starting the instance. When a shortcut is newly
assigned, it is first taken away from any other command in the same scope
(Ctrl+O from File.OpenFile, say), so the two never compete.

	pwsh -File script/exp-keybindings.ps1 [-ProcessId <devenv pid>] [-Bindings <spec>]
#>

param(
	# The experimental instance's devenv process. Defaults to the only one running.
	[int] $ProcessId,

	[string] $Bindings = $env:GIPPER_EXP_KEYBINDINGS,

	# How long to wait for a freshly started instance to register its automation object.
	[int] $TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. "$PSScriptRoot\common.ps1"
. "$PSScriptRoot\visualstudio.ps1"

if ([string]::IsNullOrWhiteSpace($Bindings))
{
	Write-Host "[keys] No GIPPER_EXP_KEYBINDINGS set; nothing to bind."
	return
}

$requested = foreach ($entry in $Bindings -split ';' | Where-Object { $_.Trim() })
{
	$command, $bindingList = $entry.Trim() -split '=', 2
	foreach ($binding in "$bindingList" -split '\|')
	{
		if (-not $binding -or $binding -notmatch '::')
		{
			throw "Bad keybinding '$entry'. Expected Command=Scope::Keys[|Scope::Keys], e.g. View.GipperProjectWindow=Global::Ctrl+O."
		}
		[pscustomobject] @{ Command = $command.Trim(); Binding = $binding.Trim() }
	}
}

if (-not $ProcessId)
{
	$vs = Get-GipperVisualStudio
	$devenv = Join-Path $vs.InstallationPath 'Common7\IDE\devenv.exe'
	$exp = @(Get-CimInstance Win32_Process -Filter "Name = 'devenv.exe'" |
		Where-Object { $_.ExecutablePath -eq $devenv -and $_.CommandLine -match '/rootsuffix\s+Exp' })
	if ($exp.Count -ne 1)
	{
		throw "Expected one running experimental instance, found $($exp.Count). Pass -ProcessId."
	}
	$ProcessId = $exp[0].ProcessId
}

# The running object table lists each Visual Studio's DTE as !VisualStudio.DTE.<version>:<pid>.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public static class GipperRot
{
	[DllImport("ole32.dll")] private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable rot);
	[DllImport("ole32.dll")] private static extern int CreateBindCtx(int reserved, out IBindCtx ctx);

	public static object FindDte(int processId)
	{
		IRunningObjectTable rot;
		IBindCtx ctx;
		Marshal.ThrowExceptionForHR(GetRunningObjectTable(0, out rot));
		Marshal.ThrowExceptionForHR(CreateBindCtx(0, out ctx));

		IEnumMoniker monikers;
		rot.EnumRunning(out monikers);
		var one = new IMoniker[1];
		while (monikers.Next(1, one, IntPtr.Zero) == 0)
		{
			string name;
			one[0].GetDisplayName(ctx, null, out name);
			if (name.StartsWith("!VisualStudio.DTE.") && name.EndsWith(":" + processId))
			{
				object dte;
				rot.GetObject(one[0], out dte);
				return dte;
			}
		}
		return null;
	}
}
'@

# Visual Studio rejects automation calls while it is busy (RPC_E_CALL_REJECTED); retry those.
function Invoke-Dte([scriptblock] $Action)
{
	for ($attempt = 1; ; ++$attempt)
	{
		try { return & $Action }
		catch
		{
			if ($attempt -ge 60 -or $_.Exception.HResult -notin @(0x80010001, 0x8001010A)) { throw }
			Start-Sleep -Milliseconds 500
		}
	}
}

# Right after startup Visual Studio can also reject a command lookup or binding change outright ("Value does not fall
# within the expected range") while its command table settles; retry anything until the deadline.
function Invoke-DteUntilReady([scriptblock] $Action)
{
	while ($true)
	{
		try { return Invoke-Dte $Action }
		catch
		{
			if ((Get-Date) -gt $deadline) { throw }
			Start-Sleep -Seconds 2
		}
	}
}

function Get-Bindings($Command)
{
	return @(Invoke-Dte { $Command.Bindings } | ForEach-Object { [string] $_ })
}

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$dte = $null
# A starting instance registers its automation object before its command table is ready; wait for both.
while (-not ($dte = [GipperRot]::FindDte($ProcessId)) -or -not (Invoke-Dte { $dte.Commands }))
{
	if ((Get-Date) -gt $deadline) { throw "The experimental instance (pid $ProcessId) did not get its automation object ready in time." }
	Start-Sleep -Seconds 2
}

$allCommands = $null
foreach ($item in $requested)
{
	while (-not ($command = Invoke-DteUntilReady { $dte.Commands.Item($item.Command) }))
	{
		if ((Get-Date) -gt $deadline) { throw "Command $($item.Command) not found." }
		Start-Sleep -Seconds 2
	}
	$current = Get-Bindings $command
	if ($current -contains $item.Binding)
	{
		Write-Host "[keys] $($item.Command) already has $($item.Binding)."
		continue
	}

	# Take the shortcut from whichever commands have it now. Scanning every command is slow, but happens only when
	# a binding is first assigned.
	if (-not $allCommands)
	{
		Write-Host "[keys] Looking for commands that already use these shortcuts (once; can take a minute)..."
		$allCommands = @(Invoke-Dte { $dte.Commands } | Where-Object { $_.Name })
	}
	foreach ($other in $allCommands)
	{
		# A few internal commands refuse to report their bindings; they cannot hold ours either.
		try { $otherBindings = Get-Bindings $other } catch { continue }
		if ($otherBindings -contains $item.Binding -and $other.Name -ne $item.Command)
		{
			$kept = @($otherBindings | Where-Object { $_ -ne $item.Binding })
			Invoke-DteUntilReady { $other.Bindings = [object[]] $kept } | Out-Null
			Write-Host "[keys] Removed $($item.Binding) from $($other.Name)."
		}
	}

	Invoke-DteUntilReady { $command.Bindings = [object[]] (@($current) + $item.Binding) } | Out-Null
	Write-Host "[keys] Bound $($item.Binding) to $($item.Command)."
}
