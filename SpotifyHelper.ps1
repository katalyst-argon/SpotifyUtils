param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [int]$ParentPid = 0
)

# Reads the Windows media session for Spotify (same source as the volume/media flyout),
# writes nowplaying.json + cover_N.img into $OutDir, and executes playback commands
# (cmd_*.txt files dropped there by the plugin: toggle / next / prev / seek:<ms>).
#
# v1.3 changes:
#  - playback commands (play/pause, next, previous, seek)
#  - thumbnails: stream is read with several fallbacks, re-encoded to a clean 320px PNG
#    (so Unity can always decode it), and a stale cover from the previous track is not accepted
#  - more detailed logging in helper.log (thumbnail type/size, failures)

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

# ---- logging (de-duplicated so a repeating error can't flood the file) ----
$script:lastLog = ''
try { Set-Content -Path $logPath -Value '' -Encoding UTF8 } catch { }
function Log([string]$msg) {
    if ($msg -eq $script:lastLog) { return }
    $script:lastLog = $msg
    try { Add-Content -Path $logPath -Value ("[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $msg) -Encoding UTF8 } catch { }
}

Log "Helper started (PowerShell $($PSVersionTable.PSVersion), System.Drawing: $($script:hasDrawing))"

# clean leftovers from a previous run
Get-ChildItem -Path $OutDir -Filter 'cover_*.img' -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-Item $_.FullName -Force } catch { } }
Get-ChildItem -Path $OutDir -Filter 'cmd_*.txt' -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-Item $_.FullName -Force } catch { } }

function Write-State($state) {
    $tmp = "$jsonPath.tmp"
    [System.IO.File]::WriteAllText($tmp, ($state | ConvertTo-Json -Compress), $utf8)
    Move-Item -Force $tmp $jsonPath
}

# ---- playback commands ----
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
                default { Log "Unknown command: $cmd" }
            }
        }
        catch { Log "Command '$cmd' failed: $($_.Exception.Message)" }
    }
    return $true
}

# ---- thumbnail ----
function Read-Thumbnail($thumb) {
    $stream = Await ($thumb.OpenReadAsync()) $streamType
    try {
        $size = [uint64]$stream.Size
        Log "Thumbnail stream: type=$($stream.ContentType) size=$size"

        # 1) WinRT DataReader, read in chunks until the stream ends. Spotify's stream reports
        #    size 0 until it is actually read, so the reported size must not be trusted.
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

        # 2) .NET wrapper via reflection (direct calls can't bind to the COM object)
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

# Backup source: look the cover up online (iTunes Search API, no key needed). Best-effort match.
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

# Re-encode whatever Windows hands us to a square PNG (max 320px) that Unity can always decode.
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
            # Windows sometimes still serves the PREVIOUS track's art for a moment after a track change.
            $hash = [BitConverter]::ToString($md5.ComputeHash($bytes))
            if ($script:staleHash -and $hash -eq $script:staleHash -and $script:coverTries -lt 8) { return $null }
        }
        else { $bytes = $null; Log "Thumbnail was empty (try $($script:coverTries))" }
    }
    else { Log "Spotify has no thumbnail for this track yet (try $($script:coverTries))" }

    # Spotify gave us nothing usable: after a few tries, look the cover up online (once per track)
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

    # drop older covers (best effort)
    Get-ChildItem -Path $OutDir -Filter 'cover_*.img' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ne $name } |
        ForEach-Object { try { Remove-Item $_.FullName -Force } catch { } }
    return $name
}

# ---- main loop ----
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
while ($true) {
    # exit when the game closes (checked every 2s - Get-Process is slow compared to our 60ms loop)
    if ($ParentPid -gt 0 -and [DateTime]::UtcNow -ge $nextParentCheck) {
        $nextParentCheck = [DateTime]::UtcNow.AddSeconds(2)
        if (-not (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)) { break }
    }

    try {
        $session = $mgr.GetSessions() | Where-Object { $_.SourceAppUserModelId -match 'spotify' } | Select-Object -First 1

        # commands first, every loop (so buttons feel instant)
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
                    Write-State ([ordered]@{ hasSession = $false; playing = $false; title = ''; artist = ''; album = ''; cover = ''; posMs = 0; durMs = 0 })
                    $lastSig = 'none'
                    $lastWriteAt = [DateTime]::UtcNow
                }
            }
            else {
                $props = Await ($session.TryGetMediaPropertiesAsync()) $propsType
                $playing = ([int]$session.GetPlaybackInfo().PlaybackStatus -eq 4)   # 4 = Playing, 5 = Paused

                # new track -> reset the cover state
                $key = "$($props.Title)|$($props.Artist)|$($props.AlbumTitle)"
                if ($key -ne $lastKey) {
                    $sameAlbum = ([string]$props.AlbumTitle -eq $lastAlbum)
                    $lastKey = $key
                    $lastAlbum = [string]$props.AlbumTitle
                    $coverName = ''
                    $script:coverTries = 0
                    # same album -> same art, nothing to wait for; different album -> don't accept the old art again
                    $script:staleHash = if ($sameAlbum) { '' } else { $script:lastCoverHash }
                }

                # keep trying until we actually get a thumbnail (up to ~15s)
                if (-not $coverName -and $script:coverTries -lt 30) {
                    $script:coverTries++
                    try {
                        $n = Save-Cover $props $key
                        if ($n) { $coverName = $n }
                        elseif ($script:coverTries -eq 30) { Log "Gave up waiting for a thumbnail: $key" }
                    }
                    catch { Log "Thumbnail read failed (try $($script:coverTries)): $($_.Exception.Message)" }
                }

                # timeline
                $tl = $session.GetTimelineProperties()
                $end = ($tl.EndTime - $tl.StartTime).TotalSeconds
                $pos = ($tl.Position - $tl.StartTime).TotalSeconds
                if ($end -lt 0) { $end = 0 }
                if ($playing) {
                    # Position is "as of LastUpdatedTime", so add the time since then
                    $age = ([DateTimeOffset]::UtcNow - $tl.LastUpdatedTime).TotalSeconds
                    if ($age -gt 0 -and $age -lt 7200) { $pos += $age }
                }
                if ($end -gt 0 -and $pos -gt $end) { $pos = $end }
                if ($pos -lt 0) { $pos = 0 }

                # only write when something changed, the user seeked, or as a 5s heartbeat
                $now = [DateTime]::UtcNow
                $sinceWrite = ($now - $lastWriteAt).TotalSeconds
                $expected = $lastWritePos
                if ($lastPlaying) { $expected += $sinceWrite }
                $sig = "$key|$playing|$coverName|$([int]($end * 1000))"

                if ($sig -ne $lastSig -or [math]::Abs($pos - $expected) -gt 1.5 -or $sinceWrite -gt 5) {
                    Write-State ([ordered]@{
                            hasSession = $true
                            playing    = $playing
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
