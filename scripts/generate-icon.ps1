param(
    [string]$OutputIco = (Resolve-Path "$PSScriptRoot\.." | ForEach-Object { Join-Path $_.Path 'assets\dict.ico' }),
    [string]$WebPng = (Resolve-Path "$PSScriptRoot\.." | ForEach-Object { Join-Path $_.Path 'internal\webui\static\icon-192.png' })
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-DictPngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
            $g.Clear([System.Drawing.Color]::Transparent)

            $pad = [Math]::Max(0, [int]($size * 0.06))
            $rect = New-Object System.Drawing.Rectangle($pad, $pad, ($size - 2*$pad), ($size - 2*$pad))
            $radius = [Math]::Max(3, [int]($size * 0.23))
            $path = New-Object System.Drawing.Drawing2D.GraphicsPath
            $d = $radius * 2
            $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
            $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
            $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
            $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
            $path.CloseFigure()

            $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(66,132,247), [System.Drawing.Color]::FromArgb(37,91,211), 45)
            try { $g.FillPath($brush, $path) } finally { $brush.Dispose(); $path.Dispose() }

            # Subtle accent dot to distinguish Dict from generic blue tiles at small sizes.
            $dotSize = [Math]::Max(2, [int]($size * 0.11))
            $dotBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255,205,105))
            try { $g.FillEllipse($dotBrush, $rect.Right - $dotSize*2.0, $rect.Y + $dotSize*1.2, $dotSize, $dotSize) } finally { $dotBrush.Dispose() }

            $fontSize = [float]($size * 0.56)
            $font = New-Object System.Drawing.Font('Microsoft YaHei', $fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
            $textBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
            try {
                $format = New-Object System.Drawing.StringFormat
                $format.Alignment = [System.Drawing.StringAlignment]::Center
                $format.LineAlignment = [System.Drawing.StringAlignment]::Center
                $textRect = New-Object System.Drawing.RectangleF(0, [float]($size * -0.035), [float]$size, [float]$size)
                $g.DrawString('辞', $font, $textBrush, $textRect, $format)
                $format.Dispose()
            } finally { $font.Dispose(); $textBrush.Dispose(); $g.Dispose() }
        } finally { $g.Dispose() }
        $ms = New-Object System.IO.MemoryStream
        try { $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); return ,$ms.ToArray() } finally { $ms.Dispose() }
    } finally { $bmp.Dispose() }
}

New-Item -ItemType Directory -Force -Path (Split-Path $OutputIco -Parent), (Split-Path $WebPng -Parent) | Out-Null
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = New-Object System.Collections.Generic.List[byte[]]
foreach ($s in $sizes) { $images.Add((New-DictPngBytes $s)) }
[System.IO.File]::WriteAllBytes($WebPng, (New-DictPngBytes 192))

$fs = [System.IO.File]::Open($OutputIco, [System.IO.FileMode]::Create)
try {
    $bw = New-Object System.IO.BinaryWriter($fs)
    try {
        $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($i=0; $i -lt $sizes.Count; $i++) {
            $dim = $sizes[$i]; if ($dim -ge 256) { $dim = 0 }
            $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
            $bw.Write([uint16]1); $bw.Write([uint16]32)
            $bw.Write([uint32]$images[$i].Length); $bw.Write([uint32]$offset)
            $offset += $images[$i].Length
        }
        foreach ($img in $images) { $bw.Write($img) }
        $bw.Flush()
    } finally { $bw.Dispose() }
} finally { $fs.Dispose() }
Write-Host "Icon generated: $OutputIco (and $WebPng)" -ForegroundColor Green
