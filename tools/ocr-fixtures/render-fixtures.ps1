<#
.SYNOPSIS
  Renders synthetic OCR test images from fixtures.json into tests/fixtures/ocr.

.DESCRIPTION
  Each text is drawn with GDI+ (ClearType, like Windows UI text) at every size and theme listed in
  fixtures.json. For every image <lang>-<name>-<size>px-<theme>.png a matching .txt holds the exact
  text, one rendered line per line. Right-to-left languages are drawn right-aligned, right to left.

  Runs in Windows PowerShell 5.1, which ships System.Drawing:
    powershell.exe -NoProfile -File tools/ocr-fixtures/render-fixtures.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$outDir = Join-Path $root 'tests\fixtures\ocr'
New-Item -ItemType Directory -Force $outDir | Out-Null

# Read as UTF-8 explicitly: Windows PowerShell would otherwise assume the ANSI code page.
$spec = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'fixtures.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
$rtlLanguages = @('he', 'ar', 'fa', 'ur', 'yi')
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$count = 0

foreach ($text in $spec.texts) {
    $rtl = $rtlLanguages -contains $text.lang
    foreach ($size in $spec.sizes) {
        foreach ($themeName in $spec.themes.PSObject.Properties.Name) {
            $theme = $spec.themes.$themeName
            $font = New-Object System.Drawing.Font($spec.font, [single]$size, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
            $format = New-Object System.Drawing.StringFormat([System.Drawing.StringFormat]::GenericTypographic)
            if ($rtl) { $format.FormatFlags = $format.FormatFlags -bor [System.Drawing.StringFormatFlags]::DirectionRightToLeft }

            # Measure the widest line to size the image.
            $probe = New-Object System.Drawing.Bitmap(1, 1)
            $g = [System.Drawing.Graphics]::FromImage($probe)
            $maxWidth = 0
            foreach ($line in $text.lines) {
                $w = $g.MeasureString($line, $font, [System.Drawing.PointF]::Empty, $format).Width
                if ($w -gt $maxWidth) { $maxWidth = $w }
            }
            $g.Dispose(); $probe.Dispose()

            $margin = [int]($size * 1.5)
            $lineHeight = [int][Math]::Ceiling($size * 1.45)
            $width = [int][Math]::Ceiling($maxWidth) + (2 * $margin)
            $height = ($lineHeight * $text.lines.Count) + (2 * $margin)

            $bitmap = New-Object System.Drawing.Bitmap($width, $height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
            $g = [System.Drawing.Graphics]::FromImage($bitmap)
            $g.Clear([System.Drawing.ColorTranslator]::FromHtml($theme.background))
            $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit
            $brush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml($theme.foreground))

            for ($i = 0; $i -lt $text.lines.Count; $i++) {
                $rect = New-Object System.Drawing.RectangleF($margin, ($margin + ($i * $lineHeight)), ($width - (2 * $margin)), $lineHeight)
                $g.DrawString($text.lines[$i], $font, $brush, $rect, $format)
            }

            $name = '{0}-{1}-{2}px-{3}' -f $text.lang, $text.name, $size, $themeName
            $bitmap.Save((Join-Path $outDir "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
            [IO.File]::WriteAllText((Join-Path $outDir "$name.txt"), (($text.lines -join "`n") + "`n"), $utf8NoBom)

            $brush.Dispose(); $g.Dispose(); $bitmap.Dispose(); $font.Dispose(); $format.Dispose()
            $count++
        }
    }
}

Write-Host "Rendered $count fixtures into $outDir"
