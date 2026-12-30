param(
    [string]$action = 'next'
)

$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$asmTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
  })[0]

function Await($op, $type) {
  if ($op -eq $null) { return $null }
  $m = $asmTask.MakeGenericMethod($type)
  $t = $m.Invoke($null, @($op))
  if (-not $t.Wait(4000)) { return $null }
  return $t.Result
}

[Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType = WindowsRuntime] | Out-Null
$mgrType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]
$mgr = Await ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]::RequestAsync()) $mgrType
if ($mgr -eq $null) { Write-Output 'ok=0'; exit }

$s = $mgr.GetCurrentSession()
if ($s -eq $null) { Write-Output 'ok=0'; exit }
$id = ([string]$s.SourceAppUserModelId).ToLower()
if ($id -match 'douyin|tiktok|抖音') { Write-Output 'ok=blacklisted'; exit }

$r = $false
switch ($action) {
  'next' { $r = Await ($s.TrySkipNextAsync()) ([bool]) }
  'prev' { $r = Await ($s.TrySkipPreviousAsync()) ([bool]) }
  'toggle' { $r = Await ($s.TryTogglePlayPauseAsync()) ([bool]) }
}
if ($r -eq $true) { Write-Output 'ok=1' } else { Write-Output 'ok=0' }
