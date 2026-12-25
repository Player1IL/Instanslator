# Developing Instanslator

.NET 10 + WPF. OCR and translation run locally; language packs are downloaded from Hugging Face.

- [Building and testing](#building-and-testing)
- [Project layout](#project-layout)
- [How it is put together](#how-it-is-put-together)
- [Adding an engine](#adding-an-engine)
- [Language packs](#language-packs)
- [Models folder](#models-folder)
- [Exporting translation models](#exporting-translation-models)
- [Getting OCR data](#getting-ocr-data)
- [Publishing packs](#publishing-packs)
- [OCR fixtures](#ocr-fixtures)
- [Command-line spikes](#command-line-spikes)

## Building and testing

```powershell
dotnet build
dotnet test
dotnet run --project src/Instanslator.App
```

Tests that need data skip themselves when it is missing: the Marian tests without exported models,
the OCR fixture tests without Tesseract data or a Windows OCR language pack.

## Project layout

```
src/Instanslator.App                      The WPF app: hotkey, snip overlay, results and Packs windows; registers the engines.
src/Instanslator.Core                     Engine-agnostic: contracts, TranslationService, OcrService, the image → translation
                                          pipeline, language packs (PackStore, PackPlanner), text and image helpers.
                                          No package references.
src/Instanslator.Translation.Marian       Translation engine: Opus-MT (Marian) models in ONNX format, ONNX Runtime.
src/Instanslator.Ocr.Windows              OCR engine: Windows.Media.Ocr (built into Windows).
src/Instanslator.Ocr.Tesseract            OCR engine: Tesseract 5 LSTM (TesseractOCR package).
src/Instanslator.Windows                  Windows-only helpers: image files, screen capture, monitors, global hotkeys.
spikes/Instanslator.Spike.Translation     Command-line harness over TranslationService.
spikes/Instanslator.Spike.Ocr             Command-line harness over OCR and the whole image pipeline.
tests/                                    xUnit v3 tests (Microsoft.Testing.Platform).
tests/fixtures/ocr                        Rendered UI-text images with their expected text.
tools/model-export                        Exports Opus-MT models to ONNX; models.json lists every pair.
tools/ocr-data                            Downloads Tesseract language data.
tools/ocr-fixtures                        Renders the OCR fixtures.
tools/packs                               Uploads packs to the Hugging Face repository.
models/translation, models/ocr            Exported / downloaded models (gitignored).
```

## How it is put together

```
PixelImage ──▶ ImageTranslator
                 │ 1. OcrService ──▶ IOcrEngine (Windows OCR, Tesseract, …)     → lines with positions
                 │ 2. TextBlockBuilder                                          → paragraphs in reading order
                 │ 3. TranslationService ──▶ ITranslationEngine ──▶ ITranslator → one translation per block
                 ▼
               ImageTranslation: each block's text, bounds and translation
```

- The app depends only on `Instanslator.Core`. Engines are registered once, in
  `src/Instanslator.App/AppServices.cs`.
- OCR and translation follow the same pattern: a service picks an engine for the language (or
  pair); `EnginePreference` decides when several qualify, otherwise registration order.
- `TextBlockBuilder` joins wrapped lines into one block (so a sentence split over lines is
  translated whole), keeps separate UI elements apart, and orders blocks right-to-left for
  Hebrew and Arabic.

### Translation

```
TranslationService ── normalizes text (TextNormalizers), splits sentences (SentenceSplitter)
        ▼
ModelCatalog: models/translation/<folder>/manifest.json → { engine, model_id, source, target, target_token? }
```

- Each model folder's `manifest.json` names the engine that loads it, so several engines can
  live side by side.
- `TranslatorCapabilities` lets the pipeline adapt: `UsesContext` engines (LLMs) get the whole text
  instead of one sentence at a time; `RequiresNetwork` marks engines the UI should flag.
- `TranslationQuality` (Fast / Accurate) is mapped by each engine to its own options
  (Marian: int8 / fp32 weights). Downloaded packs are int8 only.
- Marian decodes with beam search, using each model's `generation_config.json` (4 beams for
  Opus-MT), exactly as Hugging Face does. It finds better wording than greedy decoding ("fecal
  occult blood test" instead of "latent blood test in the stool") for about 1.7–2.5× the decoding
  time. `MarianEngineOptions.NumBeams` overrides it; 1 is greedy.
- Models covering several target languages need a tag such as `>>ara<<`. It is stored in the
  manifest as `target_token`, and the tokenizer puts it in front of every input.
- A pair with no direct model goes through English when both halves are installed (he-ru =
  he-en + en-ru), sentence by sentence (`PivotTranslator`). Such pairs appear in `AvailablePairs`
  like any other; a direct model always wins. Pivoting loads two models and roughly doubles the
  time, and mistakes in the English step carry into the result, so both halves should use the
  biggest models available.

### OCR

- An `IOcrEngine` reports the languages it can read *on this machine* (installed Windows language
  packs, Tesseract data files present), so `OcrService` only offers what works.
- Engines take a BGRA `PixelImage` and return lines in that image's coordinates; each engine does
  its own preprocessing (upscaling, inverting dark themes, grayscale).
- Windows OCR is preferred; Tesseract covers languages Windows can't read (Hebrew, for one).
- Tesseract loads only the requested language: combining it with English (`heb+eng`) made
  Tesseract read Hebrew words as Latin letters. `TesseractOcrOptions.SecondaryLanguages` turns it on.

## Adding an engine

1. Create `src/Instanslator.Translation.<Name>` or `src/Instanslator.Ocr.<Name>` referencing only
   `Instanslator.Core` (plus whatever packages the engine needs).
2. Implement the contract:
   - Translation: `ITranslationEngine` (stable `Id`, `Load`) and `ITranslator` (`TranslateAsync`).
     File-based models get a `manifest.json` with `"engine": "<your Id>"`; non-file models (a cloud
     service) are returned from `GetBuiltInModels()`.
   - OCR: `IOcrEngine` (`Id`, `Languages`, `RecognizeAsync`).
3. Register it in `src/Instanslator.App/AppServices.cs` (and in the spikes' `Program.cs` to benchmark it).
4. Add tests. `tests/Instanslator.Core.Tests/Translation/FakeEngine.cs` and
   `tests/Instanslator.Core.Tests/Ocr/FakeOcrEngine.cs` show the minimal contracts.

Nothing in Core or in other engines changes.

## Language packs

Packs live in the public Hugging Face repository
[`Player1IL/instanslator-packs`](https://huggingface.co/Player1IL/instanslator-packs), in the same
layout as the models folder:

```
translation/<src>-<tgt>/        int8 encoder and merged decoder, tokenizer files, config, manifest.json
ocr/tesseract/<code>.traineddata
README.md                       model card with the attribution CC BY 4.0 requires
```

- `PackStore` reads the file list once from the Hub's tree API, downloads into
  `models/.staging/`, checks every file (SHA-256 for LFS files, the git blob SHA-1 for small
  ones) and only then replaces the installed copy, as one folder or file move.
- `PackPlanner` works out what a pair still needs: OCR data for the source language, and a direct
  model or the missing halves of the way through English. The app shows the result as a
  **Download** button or as the reason the pair can't work.
- After a download or removal the app rebuilds its services, so nothing holds a pack's files open.

## Models folder

The app looks for models, in order, in:

1. `INSTANSLATOR_MODELS` (the Packs window can't change the folder then),
2. the folder chosen in **Packs → Change…**, saved in `%LOCALAPPDATA%\Instanslator\settings.json`,
3. the nearest `models` folder at or above the app's folder (the repository's during development),
4. `%LOCALAPPDATA%\Instanslator\models`.

`ModelsFolder.MoveContentsAsync` moves packs to a new folder: renamed in place on the same drive,
copied then deleted across drives, after a free-space check.

## Exporting translation models

Developer machine only; needs Python 3.11+. Every pair and its Hugging Face model is listed in
`tools/model-export/models.json`.

```powershell
./tools/model-export/export-models.ps1                      # export every listed pair not exported yet
./tools/model-export/export-models.ps1 -Pair fr-en          # add a pair: finds the Opus-MT model, exports, adds to models.json
./tools/model-export/export-models.ps1 -Pair fr-en -DryRun  # show which model would be used, change nothing
./tools/model-export/export-models.ps1 -Pair de-en -Model Helsinki-NLP/opus-mt-de-en  # pick the model yourself
./tools/model-export/export-models.ps1 -Pair en-ar -TargetToken '>>ara<<'              # model with several target languages
./tools/model-export/export-models.ps1 -Pair en-ru -Force   # re-export
```

- A new pair is looked up as `Helsinki-NLP/opus-mt-tc-big-<src>-<tgt>`, then
  `Helsinki-NLP/opus-mt-<src>-<tgt>`. Prefer the tc-big models: they translate noticeably better.
- A model with several target languages needs `-TargetToken`; the export lists the valid tags if
  it is missing or wrong.
- The first run creates `tools/.venv`; downloads are cached in `tools/.cache` (safe to delete).
- Each pair gets the ONNX files (fp32 and int8), tokenizer files and `manifest.json` in
  `models/translation/<pair>/`. If `tools/model-export/samples/<source>.txt` exists, it also gets
  `reference.json` (Hugging Face greedy and beam-search translations), which the spike's check and
  the Marian tests compare against automatically.
- Known gaps: both Korean tc-big models on Hugging Face are broken conversions (they output
  nonsense in Python too), and there is no direct Portuguese → English model
  (`opus-mt-ROMANCE-en` is used).

## Getting OCR data

```powershell
./tools/ocr-data/get-tessdata.ps1                     # heb + eng from tessdata_best into models/ocr/tesseract
./tools/ocr-data/get-tessdata.ps1 -Language rus,ara   # more languages
./tools/ocr-data/get-tessdata.ps1 -Fast               # smaller, faster, less accurate models
```

Windows OCR needs no download for languages whose Windows language pack includes OCR
(Settings → Time & language → Language & region).

## Publishing packs

```powershell
tools/.venv/Scripts/hf.exe auth login              # once, with a write token
./tools/packs/publish-packs.ps1 -DryRun            # list the files and show the model card
./tools/packs/publish-packs.ps1                    # every exported pair, the Tesseract data and the model card
./tools/packs/publish-packs.ps1 -Pair he-en -SkipOcr
```

Only the int8 model, tokenizer, config and manifest files are uploaded. Each pack folder on the
Hub is replaced as a whole; unchanged files are skipped. The model card credits each original
model, as CC BY 4.0 requires.

## OCR fixtures

`tools/ocr-fixtures/fixtures.json` lists texts, font sizes and light/dark themes;
`render-fixtures.ps1` (Windows PowerShell 5.1) draws them with ClearType into `tests/fixtures/ocr`,
each image next to a `.txt` with its expected lines. Add a text or size and re-run; the tests pick up
new fixtures automatically.

## Command-line spikes

```powershell
# Translation
dotnet run --project spikes/Instanslator.Spike.Translation -- --list
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair en-ru
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-ru --text "שלום"        # through English
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --quality accurate --report spike-results-he-en.md
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --interactive

# OCR
dotnet run --project spikes/Instanslator.Spike.Ocr -- --list
dotnet run --project spikes/Instanslator.Spike.Ocr -- --image screenshot.png --lang he                  # OCR only
dotnet run --project spikes/Instanslator.Spike.Ocr -- --image screenshot.png --pair he-en              # OCR + translation
dotnet run --project spikes/Instanslator.Spike.Ocr -- --bench tests/fixtures/ocr --report spike-results-ocr.md
```

With no `--text`, the translation spike checks itself against the model's `reference.json`;
`--beams 1` compares greedy decoding instead of beam search. After changing the samples, refresh an
existing export's reference with
`export_marian.py <model-id> models/translation/<pair> --source <src> --target <tgt> --samples <file> --reference-only`.
`--bench` scores every engine and upscale factor on the fixtures (character error rate and time).
