<#
.SYNOPSIS
  Uploads the language packs to the Hugging Face repo the app downloads them from.

.DESCRIPTION
  Translation: models/translation/<pair>  ->  translation/<pair>/
    Only the files the app reads: the int8 ONNX model, tokenizer, config and manifest.
    fp32 files and reference.json stay local.
  OCR: models/ocr/tesseract/*.traineddata  ->  ocr/tesseract/
  Model card: README.md, generated from the manifests (attribution required by CC-BY 4.0).

  Each pack folder on the Hub is replaced as a whole, so files removed locally disappear there too.
  Needs a one-time login with a write token:  tools/.venv/Scripts/hf.exe auth login

.EXAMPLE
  ./tools/packs/publish-packs.ps1 -DryRun
  Lists what would be uploaded, uploads nothing.

.EXAMPLE
  ./tools/packs/publish-packs.ps1 -Pair he-en,en-ru -SkipOcr
#>
param(
    # Hugging Face model repo that holds the packs.
    [string]$Repo = 'Player1IL/instanslator-packs',

    # Pairs to upload, e.g. he-en. Default: every exported pair.
    [string[]]$Pair,

    # Do not upload the Tesseract data.
    [switch]$SkipOcr,

    # Print the plan, upload nothing.
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$root = (Resolve-Path "$PSScriptRoot/../..").Path
$translationRoot = Join-Path $root 'models/translation'
$ocrRoot = Join-Path $root 'models/ocr/tesseract'
$hf = Join-Path $root 'tools/.venv/Scripts/hf.exe'

# What MarianTranslator and MarianTokenizer read. target_vocab.json exists only for some models.
$required = 'encoder_model_int8.onnx', 'decoder_model_merged_int8.onnx', 'source.spm', 'vocab.json',
            'config.json', 'generation_config.json', 'manifest.json'
$optional = 'target_vocab.json'

$pairs = if ($Pair) { $Pair | ForEach-Object { $_.Trim().ToLowerInvariant() } }
         else { Get-ChildItem $translationRoot -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'manifest.json') } | ForEach-Object Name }

$packs = foreach ($name in $pairs) {
    $dir = Join-Path $translationRoot $name
    $missing = $required | Where-Object { -not (Test-Path (Join-Path $dir $_)) }
    if ($missing) {
        throw "$name is missing $($missing -join ', ') in $dir. Export it with tools/model-export/export-models.ps1 -Pair $name."
    }

    $files = @($required) + @($optional | Where-Object { Test-Path (Join-Path $dir $_) })
    $manifest = Get-Content (Join-Path $dir 'manifest.json') -Raw | ConvertFrom-Json
    [pscustomobject]@{
        Pair     = $name
        Dir      = $dir
        Files    = $files
        Manifest = $manifest
        MB       = [math]::Round(($files | ForEach-Object { (Get-Item (Join-Path $dir $_)).Length } | Measure-Object -Sum).Sum / 1MB)
    }
}

$ocrFiles = if ($SkipOcr -or -not (Test-Path $ocrRoot)) { @() } else { @(Get-ChildItem $ocrRoot -Filter '*.traineddata') }

foreach ($p in $packs) {
    Write-Host ("translation/{0,-8} {1,5} MB  {2} {3}" -f $p.Pair, $p.MB, $p.Manifest.model_id, $p.Manifest.target_token)
}
foreach ($f in $ocrFiles) {
    Write-Host ("ocr/tesseract/{0,-20} {1,5} MB" -f $f.Name, [math]::Round($f.Length / 1MB))
}

# Model card: every pack published so far must be credited, so list all exported pairs, not only this run's.
$allManifests = Get-ChildItem $translationRoot -Directory |
    Where-Object { Test-Path (Join-Path $_.FullName 'manifest.json') } |
    ForEach-Object { Get-Content (Join-Path $_.FullName 'manifest.json') -Raw | ConvertFrom-Json }
$rows = $allManifests | Sort-Object source, target | ForEach-Object {
    "| ``translation/$($_.source)-$($_.target)`` | [$($_.model_id)](https://huggingface.co/$($_.model_id)) |"
}
$card = @"
---
license: cc-by-4.0
tags:
  - translation
  - onnx
  - opus-mt
---

# Instanslator language packs

Offline translation models and OCR data that the Instanslator app downloads on demand.
Each folder is one pack; the app verifies every file against the checksums the Hub reports.

## Translation models (CC BY 4.0)

Opus-MT models by [Helsinki-NLP / OPUS-MT](https://github.com/Helsinki-NLP/Opus-MT), licensed
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Changes: converted to ONNX with Hugging Face
Optimum, weights quantized to int8 (dynamic quantization), decoders merged. No retraining.

| Pack | Original model |
|---|---|
$($rows -join "`n")

## OCR data (Apache 2.0)

``ocr/tesseract/*.traineddata`` are unchanged copies of
[tesseract-ocr/tessdata_best](https://github.com/tesseract-ocr/tessdata_best), licensed
[Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0).
"@

if ($DryRun) {
    Write-Host "`nModel card (README.md):`n"
    Write-Host $card
    return
}

if (-not (Test-Path $hf)) {
    throw "Hugging Face CLI not found at $hf. Run tools/model-export/export-models.ps1 once to create tools/.venv."
}

try { & $hf auth whoami | Out-Null }
catch { throw "Not logged in to Hugging Face. Run: $hf auth login  (with a write token)" }

foreach ($p in $packs) {
    Write-Host "== Uploading translation/$($p.Pair)"
    & $hf upload $Repo $p.Dir "translation/$($p.Pair)" --include @($p.Files) --delete '*' `
        --commit-message "Pack translation/$($p.Pair) ($($p.Manifest.model_id))"
}

if ($ocrFiles) {
    Write-Host '== Uploading ocr/tesseract'
    & $hf upload $Repo $ocrRoot 'ocr/tesseract' --include '*.traineddata' --commit-message 'OCR data (tessdata_best)'
}

$cardPath = Join-Path ([System.IO.Path]::GetTempPath()) 'instanslator-packs-README.md'
Set-Content $cardPath $card -Encoding utf8NoBOM
Write-Host '== Uploading model card'
& $hf upload $Repo $cardPath 'README.md' --commit-message 'Update model card'
Remove-Item $cardPath
Write-Host "== Done: https://huggingface.co/$Repo"
