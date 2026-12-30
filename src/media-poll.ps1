param(
    [int]$ParentPid = 0,
    [int]$IntervalMs = 1000,
    [int]$Fallback = 1
)

if ($IntervalMs -lt 200) { $IntervalMs = 200 }
if ($IntervalMs -gt 5000) { $IntervalMs = 5000 }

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
$propType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties]
$mgr = Await ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]::RequestAsync()) $mgrType

# 兜底：常见播放器（进程名 → 显示名），从窗口标题里读歌名
$playerMap = [ordered]@{
  'cloudmusic'      = '网易云音乐'
  'QQMusic'         = 'QQ音乐'
  'KuGou'           = '酷狗音乐'
  'kwmusic'         = '酷我音乐'
  'Spotify'         = 'Spotify'
  'foobar2000'      = 'foobar2000'
  'MusicBee'        = 'MusicBee'
  'YesPlayMusic'    = 'YesPlayMusic'
  'AIMP'            = 'AIMP'
  'PotPlayerMini64' = 'PotPlayer'
  'PotPlayerMini'   = 'PotPlayer'
  'mpc-hc64'        = 'MPC-HC'
  'vlc'             = 'VLC'
}

function Get-TitleSession {
  foreach ($k in $playerMap.Keys) {
    $procs = @(Get-Process -Name $k -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) { continue }
    foreach ($pp in $procs) {
      $t = [string]$pp.MainWindowTitle
      if ([string]::IsNullOrWhiteSpace($t)) { continue }
      if ($t -match '抖音|douyin|tiktok') { continue }
      $name = $playerMap[$k]
      $clean = $t
      $clean = $clean -replace ('\s*[-–—|]\s*' + [regex]::Escape($name) + '\s*$'), ''
      $clean = $clean.Trim()
      if ([string]::IsNullOrWhiteSpace($clean)) { continue }
      if ($clean -eq $name) { continue }
      $parts = $clean -split '\s+[-–—]\s+'
      $title = [string]$parts[0]
      $title = $title.Trim()
      if ($parts.Count -ge 2) { $artist = ([string]$parts[1]).Trim() } else { $artist = $name }
      if ([string]::IsNullOrWhiteSpace($title)) { continue }
      if ($title.Length -gt 80) { $title = $title.Substring(0, 80) }
      if ($artist.Length -gt 40) { $artist = $artist.Substring(0, 40) }
      $o = @{ ok = 1; app = $name; title = $title; artist = $artist; album = ''; status = 'Playing'; pos = 0; dur = 0 }
      return ($o | ConvertTo-Json -Compress)
    }
  }
  return $null
}

while ($true) {
    if ($ParentPid -gt 0) {
        $alive = $false
        try { $null = [System.Diagnostics.Process]::GetProcessById($ParentPid); $alive = $true } catch { $alive = $false }
        if (-not $alive) { break }
    }

    $line = '{"ok":0}'
    try {
        if ($mgr -eq $null) { $mgr = Await ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]::RequestAsync()) $mgrType }
        if ($mgr -ne $null) {
            $s = $mgr.GetCurrentSession()
            if ($s -ne $null) {
                $id = ([string]$s.SourceAppUserModelId).ToLower()
                if ($id -notmatch 'douyin|tiktok|抖音') {
                    $p = Await ($s.TryGetMediaPropertiesAsync()) $propType
                    $info = $s.GetPlaybackInfo()
                    $tl = $s.GetTimelineProperties()
                    $obj = @{
                        ok     = 1
                        app    = [string]$s.SourceAppUserModelId
                        title  = [string]$p.Title
                        artist = [string]$p.Artist
                        album  = [string]$p.AlbumTitle
                        status = [string]$info.PlaybackStatus
                        pos    = [double]$tl.Position.TotalSeconds
                        dur    = [double]$tl.EndTime.TotalSeconds
                    }
                    $line = $obj | ConvertTo-Json -Compress
                }
            }
        }
    } catch {
        $line = '{"ok":-1}'
    }

    if ($Fallback -eq 1 -and $line -eq '{"ok":0}') {
        $fb = Get-TitleSession
        if ($fb) { $line = $fb }
    }

    [Console]::Out.WriteLine($line)
    [Console]::Out.Flush()
    Start-Sleep -Milliseconds $IntervalMs
}
