Add-Type -AssemblyName System.Drawing
$dir = 'C:\wt\wu-screen-android\app\src\main\res\mipmap'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$size = 192
$bmp = New-Object System.Drawing.Bitmap($size, $size)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.Clear([System.Drawing.Color]::FromArgb(255, 14, 27, 51))
$white = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 8)
$white.LineJoin = 'Round'
$white.StartCap = 'Round'; $white.EndCap = 'Round'
$blue = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 95, 168, 255), 7)
$blue.StartCap = 'Round'; $blue.EndCap = 'Round'
$path = New-Object System.Drawing.Drawing2D.GraphicsPath
$r = 12; $x = 40; $y = 58; $w = 112; $h = 64
$path.AddArc($x, $y, $r * 2, $r * 2, 180, 90)
$path.AddArc($x + $w - $r * 2, $y, $r * 2, $r * 2, 270, 90)
$path.AddArc($x + $w - $r * 2, $y + $h - $r * 2, $r * 2, $r * 2, 0, 90)
$path.AddArc($x, $y + $h - $r * 2, $r * 2, $r * 2, 90, 90)
$path.CloseFigure()
$g.DrawPath($white, $path)
$g.DrawLine($white, 78, 122, 78, 138)
$g.DrawLine($white, 114, 122, 114, 138)
$g.DrawLine($white, 66, 138, 126, 138)
$g.DrawArc($blue, 78, 86, 36, 36, 200, 140)
$g.DrawArc($blue, 63, 78, 66, 58, 200, 140)
$fill = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 95, 168, 255))
$g.FillEllipse($fill, 92, 104, 8, 8)
$bmp.Save("$dir\ic_launcher.png", [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
(Get-ChildItem "$dir\ic_launcher.png").Length