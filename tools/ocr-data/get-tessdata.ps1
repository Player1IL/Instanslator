#requires -Version 7.3
<#
.SYNOPSIS
  Downloads Tesseract language data into models/ocr/tesseract.

.DESCRIPTION
  Files come from github.com/tesseract-ocr/tessdata_best (accurate) or tessdata_fast (smaller,
  faster). Language names are Tesseract's three-letter codes: heb, eng, rus, ara, ...
  Files that already exist are skipped unless -Force is given.

.EXAMPLE
  ./get-tessdata.ps1                  # heb and eng from tessdata_best
  ./get-tessdata.ps1 -Language rus    # add Russian
  ./get-tessdata.ps1 -Fast            # smaller files from tessdata_fast
#>
param(
    [string[]]$Language = @('heb', 'eng'),
    [switch]$Fast,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path "$PSScriptRoot/../..").Path
$target = Join-Path $root 'models/ocr/tesseract'
$repo = $Fast ? 'tessdata_fast' : 'tessdata_best'
New-Item -ItemType Directory -Force $target | Out-Null

foreach ($lang in $Language) {
    if ($lang -notmatch '^[a-z_]{3,}$') {
        throw "'$lang' is not a Tesseract language code like heb or eng."
    }

    $file = Join-Path $target "$lang.traineddata"
    if ((Test-Path $file) -and -not $Force) {
        Write-Host "$lang.traineddata already present, skip"
        continue
    }

    $url = "https://github.com/tesseract-ocr/$repo/raw/main/$lang.traineddata"
    Write-Host "Downloading $lang.traineddata from $repo"
    $temp = "$file.download"
    Invoke-WebRequest $url -OutFile $temp
    Move-Item $temp $file -Force
    '{0}.traineddata  {1:N1} MB' -f $lang, ((Get-Item $file).Length / 1MB) | Write-Host
}
