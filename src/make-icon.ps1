# Draws app.ico (sound bars and a record dot) in every size Windows uses.
Add-Type -AssemblyName System.Drawing
$pngs = foreach ($s in 16, 20, 24, 32, 48, 64, 256) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.ScaleTransform($s / 64, $s / 64)
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    foreach ($a in @(1, 1, 180), @(35, 1, 270), @(35, 35, 0), @(1, 35, 90)) { $p.AddArc($a[0], $a[1], 28, 28, $a[2], 90) }
    $p.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(28, 36, 48))), $p)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), 6; $pen.StartCap = $pen.EndCap = 'Round'
    foreach ($b in @(13, 7), @(23, 16), @(33, 10)) { $g.DrawLine($pen, $b[0], 32 - $b[1], $b[0], 32 + $b[1]) }
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(240, 68, 58))), 39, 24, 17, 17)
    $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
    [pscustomobject]@{ Size = $s; Data = $ms.ToArray() }
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\app.ico"))
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$pngs.Count); $off = 6 + 16 * $pngs.Count
foreach ($i in $pngs) { $w.Write([byte]($i.Size % 256)); $w.Write([byte]($i.Size % 256)); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$i.Data.Length); $w.Write([int]$off); $off += $i.Data.Length }
foreach ($i in $pngs) { $w.Write([byte[]]$i.Data) }
$w.Close()
