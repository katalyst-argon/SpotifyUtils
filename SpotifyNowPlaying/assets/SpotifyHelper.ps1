# now playing helper, launched hidden by the plugin
param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [int]$ParentPid = 0,
    [string]$Filter = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$script:hasDrawing = $true
try { Add-Type -AssemblyName System.Drawing } catch { $script:hasDrawing = $false }

$null = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType = WindowsRuntime]
$null = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties, Windows.Media.Control, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.IRandomAccessStreamWithContentType, Windows.Storage.Streams, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.InputStreamOptions, Windows.Storage.Streams, ContentType = WindowsRuntime]

$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
    })[0]

function Await($op, [Type]$resultType) {
    $task = $asTaskGeneric.MakeGenericMethod($resultType).Invoke($null, @($op))
    $null = $task.Wait(-1)
    $task.Result
}

$utf8 = New-Object System.Text.UTF8Encoding($false)
$jsonPath = Join-Path $OutDir 'nowplaying.json'
$logPath = Join-Path $OutDir 'helper.log'
$mgrType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]
$propsType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties]
$streamType = [Windows.Storage.Streams.IRandomAccessStreamWithContentType]

$script:lastLog = ''
try { Set-Content -Path $logPath -Value '' -Encoding UTF8 } catch { }
function Log([string]$msg) {
    if ($msg -eq $script:lastLog) { return }
    $script:lastLog = $msg
    try { Add-Content -Path $logPath -Value ("[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $msg) -Encoding UTF8 } catch { }
}

Log "Helper started (PowerShell $($PSVersionTable.PSVersion), System.Drawing: $($script:hasDrawing))"

$script:volOk = $false
try {
    Add-Type -Language CSharp -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

public static class AppVol
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int NotImpl1();
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int NotImpl1();
        [PreserveSig] int NotImpl2();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int NotImpl1();
        [PreserveSig] int NotImpl2();
        [PreserveSig] int NotImpl3();
        [PreserveSig] int NotImpl4();
        [PreserveSig] int NotImpl5();
        [PreserveSig] int NotImpl6();
        [PreserveSig] int NotImpl7();
        [PreserveSig] int NotImpl8();
        [PreserveSig] int NotImpl9();
        [PreserveSig] int NotImpl10();
        [PreserveSig] int NotImpl11();
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
    }

    static void Free(object o)
    {
        try { if (o != null) Marshal.ReleaseComObject(o); } catch { }
    }

    public static float Run(string proc, float set)
    {
        IMMDeviceEnumerator en = null;
        IMMDevice dev = null;
        object mgrObj = null;
        IAudioSessionManager2 mgr = null;
        IAudioSessionEnumerator se = null;
        float result = -1f;
        try
        {
            en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
            if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return -1f;
            Guid iid = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null) return -1f;
            mgr = (IAudioSessionManager2)mgrObj;
            if (mgr.GetSessionEnumerator(out se) != 0 || se == null) return -1f;

            int count;
            if (se.GetCount(out count) != 0) return -1f;
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl2 ctl = null;
                try
                {
                    if (se.GetSession(i, out ctl) != 0 || ctl == null) continue;
                    uint pid;
                    if (ctl.GetProcessId(out pid) != 0 || pid == 0) continue;
                    string name;
                    try { name = Process.GetProcessById((int)pid).ProcessName; }
                    catch { continue; }
                    if (!name.Equals(proc, StringComparison.OrdinalIgnoreCase)) continue;

                    ISimpleAudioVolume v = (ISimpleAudioVolume)ctl;
                    if (set >= 0f)
                    {
                        Guid g = Guid.Empty;
                        v.SetMasterVolume(set > 1f ? 1f : set, ref g);
                    }
                    float cur;
                    if (v.GetMasterVolume(out cur) == 0 && result < 0f) result = cur;
                }
                finally { Free(ctl); }
            }
        }
        catch { return -1f; }
        finally { Free(se); Free(mgr); Free(mgrObj); Free(dev); Free(en); }
        return result;
    }
}
'@
    $script:volOk = $true
}
catch { Log "Volume control unavailable: $($_.Exception.Message)" }

Get-ChildItem -Path $OutDir -Filter 'cover_*.img' -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-Item $_.FullName -Force } catch { } }
Get-ChildItem -Path $OutDir -Filter 'cmd_*.txt' -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-Item $_.FullName -Force } catch { } }

function Write-State($state) {
    $tmp = "$jsonPath.tmp"
    [System.IO.File]::WriteAllText($tmp, ($state | ConvertTo-Json -Compress), $utf8)
    Move-Item -Force $tmp $jsonPath
}

function Run-Commands($session) {
    $files = [System.IO.Directory]::GetFiles($OutDir, 'cmd_*.txt')
    if ($files.Length -eq 0) { return $false }
    [Array]::Sort($files)

    foreach ($file in $files) {
        $cmd = ''
        try { $cmd = ([System.IO.File]::ReadAllText($file)).Trim() } catch { continue }
        try { [System.IO.File]::Delete($file) } catch { }
        if (-not $session) { continue }

        try {
            switch -Regex ($cmd) {
                '^toggle$' { $null = Await ($session.TryTogglePlayPauseAsync()) ([bool]) }
                '^next$' { $null = Await ($session.TrySkipNextAsync()) ([bool]) }
                '^prev$' { $null = Await ($session.TrySkipPreviousAsync()) ([bool]) }
                '^seek:(\d+)$' {
                    $ms = [int64]$Matches[1]
                    $tl = $session.GetTimelineProperties()
                    $ticks = [int64]($tl.StartTime.Ticks + ($ms * 10000))
                    $ok = Await ($session.TryChangePlaybackPositionAsync($ticks)) ([bool])
                    if (-not $ok) { Log "Spotify refused the seek request (position $ms ms)" }
                }
                '^vol:(\d+)$' {
                    if ($script:volOk) { $null = [AppVol]::Run('Spotify', [Math]::Min(100, [int]$Matches[1]) / 100.0) }
                }
                default { Log "Unknown command: $cmd" }
            }
        }
        catch { Log "Command '$cmd' failed: $($_.Exception.Message)" }
    }
    return $true
}

function Read-Thumbnail($thumb) {
    $stream = Await ($thumb.OpenReadAsync()) $streamType
    try {
        $size = [uint64]$stream.Size
        Log "Thumbnail stream: type=$($stream.ContentType) size=$size"

        try {
            $in = $stream.GetInputStreamAt(0)
            $reader = [Windows.Storage.Streams.DataReader]::new($in)
            $reader.InputStreamOptions = [Windows.Storage.Streams.InputStreamOptions]::Partial
            $ms = New-Object System.IO.MemoryStream
            while ($ms.Length -lt 20971520) {
                $n = [int](Await ($reader.LoadAsync([uint32]65536)) ([uint32]))
                if ($n -le 0) { break }
                $buf = New-Object byte[] $n
                $reader.ReadBytes($buf)
                $ms.Write($buf, 0, $n)
            }
            if ($ms.Length -gt 0) { return , $ms.ToArray() }
            Log "DataReader read 0 bytes"
        }
        catch { Log "DataReader failed: $($_.Exception.Message)" }

        try {
            $m = [System.IO.WindowsRuntimeStreamExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsStreamForRead' -and $_.GetParameters().Count -eq 1 } | Select-Object -First 1
            $net = $m.Invoke($null, @($stream))
            $ms2 = New-Object System.IO.MemoryStream
            $net.CopyTo($ms2)
            if ($ms2.Length -gt 0) { return , $ms2.ToArray() }
        }
        catch { Log "AsStreamForRead (reflection) failed: $($_.Exception.Message)" }
        return $null
    }
    finally { try { $stream.Dispose() } catch { } }
}

function Get-OnlineCover([string]$artist, [string]$title, [string]$album) {
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $first = ($artist -split '[,;&]')[0].Trim()
        $term = [uri]::EscapeDataString("$first $title")
        $r = Invoke-RestMethod -Uri "https://itunes.apple.com/search?term=$term&entity=song&limit=8" -TimeoutSec 8
        $hits = @($r.results)
        if ($hits.Count -eq 0 -and $album) {
            $term = [uri]::EscapeDataString("$first $album")
            $r = Invoke-RestMethod -Uri "https://itunes.apple.com/search?term=$term&entity=album&limit=5" -TimeoutSec 8
            $hits = @($r.results)
        }
        if ($hits.Count -eq 0) { Log "Online cover lookup: no results for '$first - $title'"; return $null }
        $pick = $hits | Where-Object { $album -and $_.collectionName -and $_.collectionName -like "*$album*" } | Select-Object -First 1
        if (-not $pick) { $pick = $hits | Where-Object { $_.trackName -and $_.trackName -eq $title } | Select-Object -First 1 }
        if (-not $pick) { $pick = $hits[0] }
        $url = ([string]$pick.artworkUrl100) -replace '100x100', '600x600'
        if (-not $url) { return $null }
        $wc = New-Object System.Net.WebClient
        $data = $wc.DownloadData($url)
        Log "Online cover downloaded ($($data.Length) bytes) from iTunes for '$first - $title'"
        return , $data
    }
    catch { Log "Online cover lookup failed: $($_.Exception.Message)"; return $null }
}

function Normalize-Image([byte[]]$bytes) {
    $msIn = New-Object System.IO.MemoryStream (, $bytes)
    $img = [System.Drawing.Image]::FromStream($msIn)
    try {
        $side = [Math]::Min($img.Width, $img.Height)
        $sx = [int](($img.Width - $side) / 2)
        $sy = [int](($img.Height - $side) / 2)
        $out = [Math]::Min($side, 320)
        $bmp = New-Object System.Drawing.Bitmap ($out, $out, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $dest = New-Object System.Drawing.Rectangle (0, 0, $out, $out)
            $g.DrawImage($img, $dest, $sx, $sy, $side, $side, [System.Drawing.GraphicsUnit]::Pixel)
        }
        finally { $g.Dispose() }
        $msOut = New-Object System.IO.MemoryStream
        $bmp.Save($msOut, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        return , $msOut.ToArray()
    }
    finally { $img.Dispose(); $msIn.Dispose() }
}

$script:coverCounter = 0
$script:lastCoverHash = ''
$script:staleHash = ''
$script:coverTries = 0
$md5 = [System.Security.Cryptography.MD5]::Create()

$script:onlineKey = ''

function Save-Cover($props, [string]$key) {
    $hash = ''
    $bytes = $null

    if ($props.Thumbnail) {
        $bytes = Read-Thumbnail $props.Thumbnail
        if ($bytes -and $bytes.Length -ge 64) {
            $hash = [BitConverter]::ToString($md5.ComputeHash($bytes))
            if ($script:staleHash -and $hash -eq $script:staleHash -and $script:coverTries -lt 8) { return $null }
        }
        else { $bytes = $null; Log "Thumbnail was empty (try $($script:coverTries))" }
    }
    else { Log "Spotify has no thumbnail for this track yet (try $($script:coverTries))" }

    if (-not $bytes -and $script:coverTries -ge 4 -and $script:onlineKey -ne $key) {
        $script:onlineKey = $key
        $bytes = Get-OnlineCover ([string]$props.Artist) ([string]$props.Title) ([string]$props.AlbumTitle)
        if ($bytes) { $hash = [BitConverter]::ToString($md5.ComputeHash($bytes)) }
    }
    if (-not $bytes -or $bytes.Length -lt 64) { return $null }

    $data = $bytes
    if ($script:hasDrawing) {
        try { $data = Normalize-Image $bytes }
        catch { Log "Re-encode failed, using the raw bytes: $($_.Exception.Message)"; $data = $bytes }
    }

    $script:coverCounter++
    $name = "cover_$($script:coverCounter).img"
    [System.IO.File]::WriteAllBytes((Join-Path $OutDir $name), $data)
    $script:lastCoverHash = $hash
    Log "Saved $name ($($data.Length) bytes, source $($bytes.Length) bytes)"

    Get-ChildItem -Path $OutDir -Filter 'cover_*.img' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ne $name } |
        ForEach-Object { try { Remove-Item $_.FullName -Force } catch { } }
    return $name
}

$script:stickyId = ''
$filterWords = @()
if ($Filter) { $filterWords = @($Filter.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }

function Pick-Session($mgr) {
    $all = @($mgr.GetSessions())
    if ($filterWords.Count -gt 0) {
        $all = @($all | Where-Object {
                $id = [string]$_.SourceAppUserModelId
                foreach ($w in $filterWords) { if ($id -like "*$w*") { return $true } }
                return $false
            })
    }
    if ($all.Count -eq 0) { return $null }

    $playing = @($all | Where-Object { try { [int]$_.GetPlaybackInfo().PlaybackStatus -eq 4 } catch { $false } })
    $pool = if ($playing.Count -gt 0) { $playing } else { $all }

    $keep = $pool | Where-Object { $_.SourceAppUserModelId -eq $script:stickyId } | Select-Object -First 1
    if ($keep) { return $keep }

    $pick = $null
    try {
        $cur = $mgr.GetCurrentSession()
        if ($cur) { $pick = $pool | Where-Object { $_.SourceAppUserModelId -eq $cur.SourceAppUserModelId } | Select-Object -First 1 }
    } catch { }
    if (-not $pick) { $pick = $pool[0] }

    $script:stickyId = [string]$pick.SourceAppUserModelId
    Log "Using media session: $($script:stickyId)"
    return $pick
}

$mgr = Await ($mgrType::RequestAsync()) $mgrType

$lastKey = ''
$lastAlbum = ''
$coverName = ''
$lastSig = ''
$lastWriteAt = [DateTime]::UtcNow
$lastWritePos = 0.0
$lastPlaying = $false
$nextState = [DateTime]::MinValue
$boostUntil = [DateTime]::MinValue

$nextParentCheck = [DateTime]::MinValue
$session = $null
$nextPick = [DateTime]::MinValue
while ($true) {
    if ($ParentPid -gt 0 -and [DateTime]::UtcNow -ge $nextParentCheck) {
        $nextParentCheck = [DateTime]::UtcNow.AddSeconds(2)
        if (-not (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)) { break }
    }

    try {
        if ([DateTime]::UtcNow -ge $nextPick) {
            $nextPick = [DateTime]::UtcNow.AddMilliseconds(250)
            $session = Pick-Session $mgr
        }

        if (Run-Commands $session) {
            $nextState = [DateTime]::MinValue
            $boostUntil = [DateTime]::UtcNow.AddSeconds(3)
        }

        $tick = [DateTime]::UtcNow
        if ($tick -ge $nextState) {
            $nextState = $tick.AddMilliseconds($(if ($tick -lt $boostUntil) { 150 } else { 500 }))

            if (-not $session) {
                $lastKey = ''; $coverName = ''; $script:coverTries = 0
                if ($lastSig -ne 'none') {
                    Write-State ([ordered]@{ hasSession = $false; playing = $false; app = ''; vol = -1; title = ''; artist = ''; album = ''; cover = ''; posMs = 0; durMs = 0 })
                    $lastSig = 'none'
                    $lastWriteAt = [DateTime]::UtcNow
                }
            }
            else {
                $props = Await ($session.TryGetMediaPropertiesAsync()) $propsType
                $playing = ([int]$session.GetPlaybackInfo().PlaybackStatus -eq 4)

                $appId = [string]$session.SourceAppUserModelId
                $key = "$appId|$($props.Title)|$($props.Artist)|$($props.AlbumTitle)"
                if ($key -ne $lastKey) {
                    $sameAlbum = ([string]$props.AlbumTitle -ne '' -and [string]$props.AlbumTitle -eq $lastAlbum)
                    $lastKey = $key
                    $lastAlbum = [string]$props.AlbumTitle
                    $coverName = ''
                    $script:coverTries = 0
                    $script:staleHash = if ($sameAlbum) { '' } else { $script:lastCoverHash }
                }

                if (-not $coverName -and $script:coverTries -lt 30) {
                    $script:coverTries++
                    try {
                        $n = Save-Cover $props $key
                        if ($n) { $coverName = $n }
                        elseif ($script:coverTries -eq 30) { Log "Gave up waiting for a thumbnail: $key" }
                    }
                    catch { Log "Thumbnail read failed (try $($script:coverTries)): $($_.Exception.Message)" }
                }

                $tl = $session.GetTimelineProperties()
                $end = ($tl.EndTime - $tl.StartTime).TotalSeconds
                $pos = ($tl.Position - $tl.StartTime).TotalSeconds
                if ($end -lt 0) { $end = 0 }
                if ($playing) {
                    $age = ([DateTimeOffset]::UtcNow - $tl.LastUpdatedTime).TotalSeconds
                    if ($age -gt 0 -and $age -lt 7200) { $pos += $age }
                }
                if ($end -gt 0 -and $pos -gt $end) { $pos = $end }
                if ($pos -lt 0) { $pos = 0 }

                $now = [DateTime]::UtcNow
                $sinceWrite = ($now - $lastWriteAt).TotalSeconds
                $expected = $lastWritePos
                if ($lastPlaying) { $expected += $sinceWrite }
                $vol = -1
                if ($script:volOk -and $appId -like '*spotify*') {
                    $vv = [AppVol]::Run('Spotify', -1.0)
                    if ($vv -ge 0) { $vol = [int][Math]::Round($vv * 100) }
                }
                $sig = "$key|$playing|$coverName|$([int]($end * 1000))|$vol"

                if ($sig -ne $lastSig -or [math]::Abs($pos - $expected) -gt 1.5 -or $sinceWrite -gt 5) {
                    Write-State ([ordered]@{
                            hasSession = $true
                            playing    = $playing
                            app        = $appId
                            vol        = $vol
                            title      = [string]$props.Title
                            artist     = [string]$props.Artist
                            album      = [string]$props.AlbumTitle
                            cover      = $coverName
                            posMs      = [int]($pos * 1000)
                            durMs      = [int]($end * 1000)
                        })
                    $lastSig = $sig
                    $lastWriteAt = $now
                    $lastWritePos = $pos
                    $lastPlaying = $playing
                }
            }
        }
    }
    catch { Log "Loop error: $($_.Exception.Message)" }

    Start-Sleep -Milliseconds 60
}
