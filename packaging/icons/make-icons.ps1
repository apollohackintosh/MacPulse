# Generates the shared Pulse app icon (PNG sizes + a multi-size Windows .ico) into this folder.
# Run on Windows:  pwsh packaging/icons/make-icons.ps1
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot

function New-Icon([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([System.Drawing.Color]::Transparent)
  $s = $size / 1024.0
  # rounded-square background (macOS icon grid: 824 px tile inside 1024)
  $m = 100 * $s; $w = 824 * $s; $r = 185 * $s
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc($m, $m, 2*$r, 2*$r, 180, 90); $path.AddArc($m+$w-2*$r, $m, 2*$r, 2*$r, 270, 90)
  $path.AddArc($m+$w-2*$r, $m+$w-2*$r, 2*$r, 2*$r, 0, 90); $path.AddArc($m, $m+$w-2*$r, 2*$r, 2*$r, 90, 90); $path.CloseFigure()
  $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new(0, $m)), ([System.Drawing.PointF]::new(0, $m+$w)), ([System.Drawing.Color]::FromArgb(255, 44, 48, 58)), ([System.Drawing.Color]::FromArgb(255, 18, 20, 26))
  $g.FillPath($bg, $path)
  # gauge: track + arc + needle
  $cx = 512 * $s; $cy = 540 * $s; $rad = 270 * $s; $sw = 64 * $s
  $rect = [System.Drawing.RectangleF]::new($cx - $rad, $cy - $rad, 2*$rad, 2*$rad)
  $track = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(60, 255, 255, 255)), $sw
  $track.StartCap = 'Round'; $track.EndCap = 'Round'
  $g.DrawArc($track, $rect, 135, 270)
  $arcBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.PointF]::new($cx - $rad - $sw, 0)), ([System.Drawing.PointF]::new($cx + $rad + $sw, 0)), ([System.Drawing.Color]::FromArgb(255, 100, 210, 255)), ([System.Drawing.Color]::FromArgb(255, 191, 90, 242))
  $arc = New-Object System.Drawing.Pen $arcBrush, $sw
  $arc.StartCap = 'Round'; $arc.EndCap = 'Round'
  $g.DrawArc($arc, $rect, 135, 190)
  $ang = (135 + 190) * [Math]::PI / 180
  $needle = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), (34 * $s)
  $needle.StartCap = 'Round'; $needle.EndCap = 'Round'
  $g.DrawLine($needle, $cx, $cy, $cx + [Math]::Cos($ang) * ($rad - 70*$s), $cy + [Math]::Sin($ang) * ($rad - 70*$s))
  $hub = 52 * $s
  $g.FillEllipse([System.Drawing.Brushes]::White, $cx - $hub, $cy - $hub, 2*$hub, 2*$hub)
  # a pulse line under the gauge
  $pulse = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 48, 209, 88)), (30 * $s)
  $pulse.LineJoin = 'Round'; $pulse.StartCap = 'Round'; $pulse.EndCap = 'Round'
  $pts = @((300,790),(420,790),(462,720),(512,850),(560,760),(600,790),(724,790)) | ForEach-Object { [System.Drawing.PointF]::new($_[0]*$s, $_[1]*$s) }
  $g.DrawLines($pulse, [System.Drawing.PointF[]]$pts)
  $g.Dispose()
  return $bmp
}

foreach ($sz in 16, 24, 32, 48, 64, 128, 256, 512, 1024) {
  $b = New-Icon $sz; $b.Save((Join-Path $dir "pulse-$sz.png"), [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}

# .ico with PNG-compressed entries (Vista+)
$sizes = 16, 24, 32, 48, 64, 128, 256
$blobs = $sizes | ForEach-Object { [IO.File]::ReadAllBytes((Join-Path $dir "pulse-$_.png")) }
$ms = New-Object IO.MemoryStream; $bw = New-Object IO.BinaryWriter $ms
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $bw.Write([byte]$d); $bw.Write([byte]$d); $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$blobs[$i].Length); $bw.Write([UInt32]$offset)
  $offset += $blobs[$i].Length
}
foreach ($b in $blobs) { $bw.Write($b) }
[IO.File]::WriteAllBytes((Join-Path $dir 'pulse.ico'), $ms.ToArray())
# keep the repo small: drop the intermediate tiny PNGs that only feed the .ico
foreach ($sz in 16, 24, 48, 64) { Remove-Item (Join-Path $dir "pulse-$sz.png") }
"icons written to $dir"
