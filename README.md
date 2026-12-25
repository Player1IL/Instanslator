# Instanslator

Offline Windows app that translates a selected region of the screen (and later, webcam frames).
.NET 10 + WPF; OCR and translation run locally.

## Status

Translation (Spike A), OCR (Spike B) and the first app (Spike C) work: press Ctrl+Alt+T, drag around
text on screen, read the translation. A translation overlay drawn over the original text comes next.

| Pair | OCR | Translation model |
|---|---|---|
| English → Russian | Windows OCR (Tesseract as fallback) | `Helsinki-NLP/opus-mt-en-ru` |
| Hebrew → English | Tesseract 5 (Windows OCR has no Hebrew) | `Helsinki-NLP/opus-mt-tc-big-he-en` |

## Layout

```
src/Instanslator.App                      The WPF app: hotkey, snip overlay, results window; registers the engines.
src/Instanslator.Core                     Engine-agnostic: contracts, TranslationService, OcrService,
                                          the image → translation pipeline, text and image helpers.
                                          No package references.
src/Instanslator.Translation.Marian       Translation engine: Opus-MT (Marian) models in ONNX format, ONNX Runtime.
src/Instanslator.Ocr.Windows              OCR engine: Windows.Media.Ocr (built into Windows).
src/Instanslator.Ocr.Tesseract            OCR engine: Tesseract 5 LSTM (TesseractOCR package).
src/Instanslator.Windows                  Windows-only helpers: image files, screen capture, monitors, global hotkeys.
spikes/Instanslator.Spike.Translation     Command-line harness over TranslationService.
spikes/Instanslator.Spike.Ocr             Command-line harness over OCR and the whole image pipeline.
tests/                                    xUnit v3 tests (Microsoft.Testing.Platform).
tests/fixtures/ocr                        Rendered UI-text images with their expected text.
tools/model-export                        Python script that exports Opus-MT models to ONNX.
tools/ocr-data                            Downloads Tesseract language data.
tools/ocr-fixtures                        Renders the OCR fixtures.
models/translation, models/ocr            Downloaded / exported models (gitignored).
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

- The app depends only on `Instanslator.Core`. Engines are registered once at startup.
- OCR and translation follow the same pattern: a service picks an engine for the language (or
  pair); `EnginePreference` decides when several qualify, otherwise registration order.
- `TextBlockBuilder` joins wrapped lines into one block (so a sentence split over lines is
  translated whole), keeps separate UI elements apart, and orders blocks right-to-left for
  Hebrew and Arabic.

### Translation

```
TranslationService ── normalizes text (TextNormalizers), splits sentences (SentenceSplitter)
        ▼
ModelCatalog: models/translation/<folder>/manifest.json → { engine, model_id, source, target }
```

- Each model folder's `manifest.json` names the engine that loads it, so several engines can
  live side by side.
- `TranslatorCapabilities` lets the pipeline adapt: `UsesContext` engines (LLMs) get the whole text
  instead of one sentence at a time; `RequiresNetwork` marks engines the UI should flag.
- `TranslationQuality` (Fast / Accurate) is mapped by each engine to its own options
  (Marian: int8 / fp32 weights).
- Marian decodes with beam search, using each model's `generation_config.json` (4 beams for
  Opus-MT), exactly as Hugging Face does. It finds better wording than greedy decoding ("fecal
  occult blood test" instead of "latent blood test in the stool") for about 1.7–2.5× the decoding
  time. `MarianEngineOptions.NumBeams` overrides it; 1 is greedy.
- A pair with no direct model goes through English when both halves are installed (he-ru =
  he-en + en-ru), sentence by sentence (`PivotTranslator`). Such pairs appear in `AvailablePairs`
  like any other; a direct model always wins. Pivoting loads two models and roughly doubles the
  time, and mistakes in the English step carry into the result, so use the biggest models for both halves.

### OCR

- An `IOcrEngine` reports the languages it can read *on this machine* (installed Windows language
  packs, Tesseract data files present), so `OcrService` only offers what works.
- Engines take a BGRA `PixelImage` and return lines in that image's coordinates; each engine does
  its own preprocessing (upscaling, inverting dark themes, grayscale).
- Tesseract loads only the requested language: combining it with English (`heb+eng`) made
  Tesseract read Hebrew words as Latin letters. `TesseractOcrOptions.SecondaryLanguages` turns it on.

### Adding an engine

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

## Building and testing

```powershell
dotnet build
dotnet test
```

Tests that need data skip themselves when it is missing: the Marian tests without exported models,
the OCR fixture tests without Tesseract data or a Windows OCR language pack.

## Getting models

### Translation (developer machine only; needs Python 3.11+)

Supported pairs and their Hugging Face models are listed in `tools/model-export/models.json`.

```powershell
./tools/model-export/export-models.ps1                      # export every listed pair not exported yet
./tools/model-export/export-models.ps1 -Pair fr-en          # add a pair: finds the Opus-MT model, exports, adds to models.json
./tools/model-export/export-models.ps1 -Pair fr-en -DryRun  # show which model would be used, change nothing
./tools/model-export/export-models.ps1 -Pair de-en -Model Helsinki-NLP/opus-mt-de-en  # pick the model yourself
./tools/model-export/export-models.ps1 -Pair en-ru -Force   # re-export
```

A new pair is looked up as `Helsinki-NLP/opus-mt-tc-big-<src>-<tgt>`, then `Helsinki-NLP/opus-mt-<src>-<tgt>`.
Models that cover several target languages need a `>>xxx<<` tag: pass it with `-TargetToken '>>ara<<'`
(the export lists the valid tags if it is missing or wrong). It is stored in `models.json` and `manifest.json`,
and the tokenizer puts it in front of every input.

The first run creates `tools/.venv`; downloads are cached in `tools/.cache`. Each pair gets the ONNX
files (fp32 and int8), tokenizer files and `manifest.json` in `models/translation/<pair>/`. If
`tools/model-export/samples/<source>.txt` exists, it also gets `reference.json` (Hugging Face greedy and beam-search
translations), which the spike's check and the Marian tests use automatically.

### OCR

```powershell
./tools/ocr-data/get-tessdata.ps1                     # heb + eng from tessdata_best into models/ocr/tesseract
./tools/ocr-data/get-tessdata.ps1 -Language rus,ara   # more languages
./tools/ocr-data/get-tessdata.ps1 -Fast               # smaller, faster, less accurate models
```

Windows OCR needs no download for languages whose Windows language pack includes OCR
(Settings → Time & language → Language & region).

### Publishing packs

The app downloads packs from the Hugging Face repo `Player1IL/instanslator-packs`. To upload them:

```powershell
tools/.venv/Scripts/hf.exe auth login              # once, with a write token
./tools/packs/publish-packs.ps1 -DryRun            # list the files and show the model card
./tools/packs/publish-packs.ps1                    # every exported pair, the Tesseract data and the model card
./tools/packs/publish-packs.ps1 -Pair he-en -SkipOcr
```

Only the int8 model, tokenizer, config and manifest files are uploaded. Each pack folder on the Hub is replaced
as a whole. The model card credits each original model, as CC BY 4.0 requires.

### OCR fixtures

`tools/ocr-fixtures/fixtures.json` lists texts, font sizes and light/dark themes;
`render-fixtures.ps1` (Windows PowerShell 5.1) draws them with ClearType into `tests/fixtures/ocr`,
each image next to a `.txt` with its expected lines. Add a text or size and re-run; the tests pick up
new fixtures automatically.

## Running the app

```powershell
dotnet run --project src/Instanslator.App
```

Press **Ctrl+Alt+T** (or **Snip**), drag a rectangle around text, and the results window shows each
text block with its translation. Pick the language pair in the toolbar. The screen is frozen when
the snip starts, so menus and tooltips can be captured; Esc or right click cancels.

Models are found in `INSTANSLATOR_MODELS`, else the nearest `models` folder at or above the app's folder
(the repository's during development), else `%LOCALAPPDATA%\Instanslator\models`. The pickers offer
18 languages. A pair that is not installed shows a **Download** button when the pack repository has
what it needs (OCR data, a model, or both halves of the way through English); click it again to
cancel. **Packs** lists installed packs and removes them.

## Running the spikes

```powershell
# Translation
dotnet run --project spikes/Instanslator.Spike.Translation -- --list
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair en-ru
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --quality accurate --report spike-results-he-en.md
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --interactive

# OCR
dotnet run --project spikes/Instanslator.Spike.Ocr -- --list
dotnet run --project spikes/Instanslator.Spike.Ocr -- --image screenshot.png --lang he                  # OCR only
dotnet run --project spikes/Instanslator.Spike.Ocr -- --image screenshot.png --pair he-en              # OCR + translation
dotnet run --project spikes/Instanslator.Spike.Ocr -- --bench tests/fixtures/ocr --report spike-results-ocr.md
```

With no `--text`, the translation spike checks itself against the model's `reference.json`; `--beams 1`
compares greedy decoding instead of beam search. After changing the samples, refresh an existing
export's reference with `export_marian.py <model-id> models/translation/<pair> --source <src> --target <tgt> --samples <file> --reference-only`.
`--bench` scores every engine and upscale factor on the fixtures (character error rate and time).

## Licenses

- Opus-MT models: CC-BY 4.0; commercial use is allowed with attribution to the Helsinki-NLP /
  OPUS-MT project.
- Tesseract and its `tessdata_best` models: Apache 2.0.
