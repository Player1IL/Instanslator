# Instanslator

Offline Windows app that translates a selected region of the screen (and later, webcam frames).
.NET 10 + WPF; OCR and translation run locally.

## Status

Translation core and the first engine (Opus-MT through ONNX Runtime) are done and tested.

| Pair | Model |
|---|---|
| English → Russian | `Helsinki-NLP/opus-mt-en-ru` |
| Hebrew → English | `Helsinki-NLP/opus-mt-tc-big-he-en` |

## Layout

```
src/Instanslator.Core                     Engine-agnostic: contracts, TranslationService, model discovery,
                                          text normalization, sentence splitting. No package references.
src/Instanslator.Translation.Marian       Engine: Opus-MT (Marian) models in ONNX format, ONNX Runtime.
spikes/Instanslator.Spike.Translation     Command-line harness over TranslationService.
tests/                                    xUnit v3 tests (Microsoft.Testing.Platform).
tools/model-export                        Python script that exports Opus-MT models to ONNX.
models/                                   Exported models, one folder each (gitignored).
```

## How translation is put together

```
app ──▶ TranslationService ──▶ ITranslationEngine ──▶ ITranslator
          │  picks a model per language pair            (one per loaded model)
          │  normalizes text (TextNormalizers)
          │  splits sentences (SentenceSplitter)
          ▼
        ModelCatalog: models/<folder>/manifest.json → { engine, model_id, source, target }
```

- The app depends only on `Instanslator.Core`. Engines are registered once at startup.
- Each model folder's `manifest.json` names the engine that loads it, so several engines can
  live side by side in `models/`. When two engines offer the same pair,
  `TranslationServiceOptions.EnginePreference` decides; otherwise registration order.
- `TranslatorCapabilities` lets the pipeline adapt: `UsesContext` engines (LLMs) get the whole text
  instead of one sentence at a time; `RequiresNetwork` marks engines the UI should flag.
- `TranslationQuality` (Fast / Accurate) is mapped by each engine to its own options
  (Marian: int8 / fp32 weights).

### Adding a translation engine

1. Create `src/Instanslator.Translation.<Name>` referencing only `Instanslator.Core`
   (plus whatever packages the engine needs).
2. Implement `ITranslationEngine` (stable `Id`, `Load`) and `ITranslator` (`TranslateAsync`).
   - File-based models: give each model folder a `manifest.json` with `"engine": "<your Id>"`.
   - Non-file models (a cloud service): return them from `GetBuiltInModels()`.
3. Register it where engines are listed (today: `spikes/.../Program.cs`; later the app's startup).
4. Add a test project. `tests/Instanslator.Core.Tests/Translation/FakeEngine.cs` shows the
   minimal contract.

Nothing in Core or in other engines changes.

## Building and testing

```powershell
dotnet build
dotnet test
```

The Marian tests compare against Hugging Face output and skip themselves when `models/` is empty.

## Exporting models

Developer machine only; needs Python 3.11+. Supported pairs and their Hugging Face models are
listed in `tools/model-export/models.json`.

```powershell
./tools/model-export/export-models.ps1                      # export every listed pair not exported yet
./tools/model-export/export-models.ps1 -Pair fr-en          # add a pair: finds the Opus-MT model, exports, adds to models.json
./tools/model-export/export-models.ps1 -Pair fr-en -DryRun  # show which model would be used, change nothing
./tools/model-export/export-models.ps1 -Pair de-en -Model Helsinki-NLP/opus-mt-de-en  # pick the model yourself
./tools/model-export/export-models.ps1 -Pair en-ru -Force   # re-export
```

A new pair is looked up as `Helsinki-NLP/opus-mt-tc-big-<src>-<tgt>`, then `Helsinki-NLP/opus-mt-<src>-<tgt>`.
Models that cover several target languages (they need a `>>xxx<<` tag) are rejected for now.

The first run creates `tools/.venv`; downloads are cached in `tools/.cache`. Each pair gets the ONNX
files (fp32 and int8), tokenizer files and `manifest.json` in `models/<pair>/`. If
`tools/model-export/samples/<source>.txt` exists, it also gets `reference.json` (Hugging Face greedy
translations), which the spike's check and the Marian tests use automatically.

## Running the spike

```powershell
dotnet run --project spikes/Instanslator.Spike.Translation -- --list
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair en-ru
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --quality accurate --report spike-results-he-en.md
dotnet run --project spikes/Instanslator.Spike.Translation -- --pair he-en --interactive
```

With no `--text`, the spike checks itself against the model's `reference.json`.

## Licenses of the models

Opus-MT models are CC-BY 4.0: commercial use is allowed with attribution to the
Helsinki-NLP / OPUS-MT project.
