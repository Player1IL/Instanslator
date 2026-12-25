#requires -Version 7.3
<#
.SYNOPSIS
  Exports Opus-MT models to ONNX under models/.

.DESCRIPTION
  The language pairs and the Hugging Face model for each are listed in models.json.

  With no -Pair, every pair in models.json that is not exported yet is exported.
  With -Pair, only those pairs are. A pair that is not in models.json is looked up on
  Hugging Face (Helsinki-NLP/opus-mt-tc-big-<src>-<tgt>, then Helsinki-NLP/opus-mt-<src>-<tgt>)
  and added to models.json once its export succeeds.

  Sample sentences for the reference check are read from samples/<source>.txt. If that file
  does not exist the pair is still exported, without reference.json.

  The first run creates a Python environment in tools/.venv. Downloads are cached in tools/.cache.
  Deleting tools/.venv, tools/.cache and models/ removes everything this script creates.

.EXAMPLE
  ./export-models.ps1
  Exports every pair in models.json that is not exported yet.

.EXAMPLE
  ./export-models.ps1 -Pair fr-en
  Finds an Opus-MT model for French → English, exports it and adds it to models.json.

.EXAMPLE
  ./export-models.ps1 -Pair de-en -Model Helsinki-NLP/opus-mt-de-en
  Uses a specific Hugging Face model for the pair.

.EXAMPLE
  ./export-models.ps1 -Pair fr-en,es-en -DryRun
  Shows which model each pair would use, without downloading or changing anything.
#>
param(
    # Language pairs like fr-en. Default: every pair in models.json.
    [string[]]$Pair,

    # Hugging Face model id to use instead of looking one up. Needs exactly one -Pair.
    [string]$Model,

    # Target tag for models that cover several target languages, e.g. '>>ara<<'. Needs exactly
    # one -Pair. The export fails with the list of valid tags when a model needs one.
    [string]$TargetToken,

    # Re-export pairs that are already exported.
    [switch]$Force,

    # Resolve models and print the plan, then stop.
    [switch]$DryRun,

    # Do not run pip (the environment is already set up).
    [switch]$SkipInstall
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$root = (Resolve-Path "$PSScriptRoot/../..").Path
$modelsRoot = Join-Path $root 'models/translation'
$listPath = Join-Path $PSScriptRoot 'models.json'

function Read-ModelList {
    if (-not (Test-Path $listPath)) { return @() }
    return @(Get-Content $listPath -Raw | ConvertFrom-Json)
}

function Save-ModelEntry([string]$PairName, [string]$ModelId, [string]$Token) {
    $list = [System.Collections.Generic.List[object]]::new()
    foreach ($e in Read-ModelList) {
        if ($e.pair -ne $PairName) { $list.Add($e) }
    }
    $entry = [ordered]@{ pair = $PairName; model = $ModelId }
    if ($Token) { $entry.target_token = $Token }
    $list.Add([pscustomobject]$entry)
    ConvertTo-Json -InputObject @($list | Sort-Object pair) -Depth 3 | Set-Content $listPath -Encoding utf8
    Write-Host "   models.json: $PairName = $ModelId $Token"
}

# True if the model exists on Hugging Face; false if it does not. Network failures are errors.
function Test-HuggingFaceModel([string]$ModelId) {
    try {
        Invoke-RestMethod "https://huggingface.co/api/models/$ModelId" -TimeoutSec 30 | Out-Null
        return $true
    }
    catch {
        $status = [int]($_.Exception.Response.StatusCode ?? 0)
        if ($status -in 401, 404) { return $false }
        throw "Could not reach Hugging Face to look up ${ModelId}: $($_.Exception.Message)"
    }
}

function Find-OpusModel([string]$Source, [string]$Target) {
    $candidates = "Helsinki-NLP/opus-mt-tc-big-$Source-$Target", "Helsinki-NLP/opus-mt-$Source-$Target"
    foreach ($candidate in $candidates) {
        if (Test-HuggingFaceModel $candidate) { return $candidate }
    }
    throw "No Opus-MT model found for $Source-$Target (tried $($candidates -join ', ')). " +
          "Pass -Model <huggingface-id> to use a specific one."
}

if (($Model -or $TargetToken) -and @($Pair).Count -ne 1) {
    throw '-Model and -TargetToken need exactly one -Pair.'
}

$list = Read-ModelList
$requested = if ($Pair) { $Pair } else { @($list.pair) }
if (-not $requested) {
    throw 'models.json lists no pairs; pass -Pair.'
}

# Work out what to export: pair, languages, model, and whether models.json needs the entry.
$plan = foreach ($p in $requested) {
    $name = $p.Trim().ToLowerInvariant()
    if ($name -notmatch '^([a-z]{2,3})-([a-z]{2,3})$') {
        throw "'$p' is not a language pair like fr-en."
    }
    $source, $target = $Matches[1], $Matches[2]
    $listed = $list | Where-Object pair -eq $name | Select-Object -First 1

    $modelId = if ($Model) { $Model } elseif ($listed) { $listed.model } else { Find-OpusModel $source $target }
    $token = if ($TargetToken) { $TargetToken } elseif ($listed -and $listed.model -eq $modelId) { $listed.target_token } else { $null }
    $outDir = Join-Path $modelsRoot $name
    $samples = Join-Path $PSScriptRoot "samples/$source.txt"

    [pscustomobject]@{
        Pair       = $name
        Source     = $source
        Target     = $target
        Model      = $modelId
        Token      = $token
        OutDir     = $outDir
        Samples    = (Test-Path $samples) ? $samples : $null
        Save       = -not $listed -or $listed.model -ne $modelId -or $listed.target_token -ne $token
        Exported   = Test-Path (Join-Path $outDir 'manifest.json')
    }
}

foreach ($job in $plan) {
    $status = if ($job.Exported -and -not $Force) { 'already exported, skip' } elseif ($job.Exported) { 're-export' } else { 'export' }
    $notes = @()
    if ($job.Save) { $notes += 'new in models.json' }
    if (-not $job.Samples) { $notes += "no samples/$($job.Source).txt" }
    $suffix = if ($notes) { "  ($($notes -join '; '))" } else { '' }
    Write-Host ("{0,-8} {1,-40} {2,-12} {3}{4}" -f $job.Pair, $job.Model, $job.Token, $status, $suffix)
}

$todo = @($plan | Where-Object { -not $_.Exported -or $Force })
if ($DryRun -or $todo.Count -eq 0) {
    return
}

# Python environment (first run only).
$venv = Join-Path $root 'tools/.venv'
$python = Join-Path $venv 'Scripts/python.exe'
$env:HF_HOME = Join-Path $root 'tools/.cache/huggingface'
$env:PYTHONUTF8 = '1'

if (-not (Test-Path $python)) {
    Write-Host '== Creating Python environment in tools/.venv'
    python -m venv $venv
}

if (-not $SkipInstall) {
    Write-Host '== Installing export tools'
    & $python -m pip install --quiet --upgrade pip
    & $python -m pip install --quiet --prefer-binary -r (Join-Path $PSScriptRoot 'requirements.txt')
}

foreach ($job in $todo) {
    if (Test-Path $job.OutDir) {
        Remove-Item $job.OutDir -Recurse -Force
    }

    $exportArgs = @($job.Model, $job.OutDir, '--source', $job.Source, '--target', $job.Target)
    if ($job.Token) {
        $exportArgs += @('--target-token', $job.Token)
    }
    if ($job.Samples) {
        $exportArgs += @('--samples', $job.Samples)
    }
    else {
        Write-Warning "No samples/$($job.Source).txt: $($job.Pair) is exported without reference.json, so the reference check is unavailable."
    }

    & $python (Join-Path $PSScriptRoot 'export_marian.py') @exportArgs

    if ($job.Save) {
        Save-ModelEntry $job.Pair $job.Model $job.Token
    }
}
