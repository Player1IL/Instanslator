"""Export an Opus-MT (Marian) model to ONNX for Instanslator.

Writes into OUT_DIR:
  encoder_model.onnx, decoder_model_merged.onnx           fp32
  encoder_model_int8.onnx, decoder_model_merged_int8.onnx dynamic int8 weights
  source.spm, target.spm, vocab.json, config.json, ...    tokenizer + config
  manifest.json                                           model id and language pair
  reference.json                                          Hugging Face token ids plus greedy and
                                                          beam-search translations, for the C# side
                                                          to compare (only with --samples)

--reference-only rewrites just reference.json in an existing export.
"""

import argparse
import json
import sys
from pathlib import Path


def read_samples(path: Path) -> list[str]:
    lines = path.read_text(encoding="utf-8").splitlines()
    return [line.strip() for line in lines if line.strip() and not line.lstrip().startswith("#")]


# Must match MarianEngine.EngineId: manifest.json tells the app which engine loads the folder.
ENGINE_ID = "marian-onnx"

UNMERGED_DECODERS = ("decoder_model", "decoder_with_past_model")


def check_supported(model_id: str, target_token: str | None) -> None:
    """Fail fast, before the slow export, on models Instanslator cannot run."""
    from transformers import AutoConfig, MarianTokenizer

    model_type = AutoConfig.from_pretrained(model_id).model_type
    if model_type != "marian":
        sys.exit(f"{model_id} is a '{model_type}' model; this exporter only handles Marian (Opus-MT) models.")

    # Models covering several target languages need a >>xxx<< tag in front of every input naming
    # the language to produce. It is chosen explicitly (e.g. Chinese offers >>cmn_Hans<< and
    # >>cmn_Hant<<), stored in manifest.json, and MarianTokenizer puts it first.
    codes = MarianTokenizer.from_pretrained(model_id).supported_language_codes
    if codes and target_token not in codes:
        problem = "needs" if target_token is None else f"does not offer {target_token}; it needs"
        sys.exit(
            f"{model_id} covers several target languages and {problem} one of these target tags: "
            f"{', '.join(codes)}. Pass it with --target-token (export-models.ps1 -TargetToken)."
        )
    if target_token and not codes:
        sys.exit(f"{model_id} translates into one language only; drop --target-token.")


def export_onnx(model_id: str, out: Path) -> None:
    from optimum.exporters.onnx import main_export

    # Keep the two decoders separate: they are quantized first and merged afterwards (see quantize()).
    main_export(model_id, output=out, task="text2text-generation-with-past", no_post_process=True)
    for name in ("encoder_model", *UNMERGED_DECODERS):
        if not (out / f"{name}.onnx").exists():
            sys.exit(f"Export did not produce {name}.onnx.")


def quantize(out: Path) -> None:
    """Dynamic int8 weights. Must run on the unmerged decoders: in a merged decoder the weights
    live in the outer graph and the MatMuls inside If branches, which quantize_dynamic skips."""
    from onnxruntime.quantization import QuantType, quantize_dynamic

    for name in ("encoder_model", *UNMERGED_DECODERS):
        quantize_dynamic(out / f"{name}.onnx", out / f"{name}_int8.onnx", weight_type=QuantType.QInt8)


def merge(out: Path, suffix: str) -> None:
    """Merge decoder + decoder-with-past into one graph with a use_cache_branch input.
    Shared weights are stored once, so the merged file is about the size of one decoder."""
    from optimum.onnx import merge_decoders

    parts = [out / f"{name}{suffix}.onnx" for name in UNMERGED_DECODERS]
    # strict=False: the with-past decoder has no present.*.encoder.* outputs (cross-attention
    # keys/values never change), so the merge fills them with empty tensors in that branch.
    # MarianTranslator reads them from the first step only.
    merge_decoders(*parts, save_path=out / f"decoder_model_merged{suffix}.onnx", strict=False)
    for part in parts:
        part.unlink(missing_ok=True)
        part.with_name(part.name + "_data").unlink(missing_ok=True)


def write_reference(model_id: str, out: Path, samples: list[str], target_token: str | None) -> None:
    import torch
    from transformers import MarianMTModel, MarianTokenizer

    tokenizer = MarianTokenizer.from_pretrained(model_id)
    model = MarianMTModel.from_pretrained(model_id).eval()

    # Both decodings: greedy (num_beams=1) and the model's own generation settings (beam search,
    # num_beams=4 for Opus-MT), which is what the app uses.
    num_beams = model.generation_config.num_beams or 1
    results = []
    for source in samples:
        # The tokenizer turns a leading >>xxx<< into its token id, like MarianTokenizer in C#.
        batch = tokenizer([f"{target_token} {source}" if target_token else source], return_tensors="pt")
        with torch.no_grad():
            greedy = model.generate(**batch, num_beams=1, do_sample=False, max_new_tokens=256)
            beam = model.generate(**batch, do_sample=False, max_new_tokens=256)
        results.append(
            {
                "source": source,
                "input_ids": batch["input_ids"][0].tolist(),
                "greedy": tokenizer.decode(greedy[0], skip_special_tokens=True),
                "beam": tokenizer.decode(beam[0], skip_special_tokens=True),
            }
        )
        print(f"  {source}\n  greedy -> {results[-1]['greedy']}\n  beam   -> {results[-1]['beam']}")

    (out / "reference.json").write_text(
        json.dumps(
            {"model_id": model_id, "num_beams": num_beams, "samples": results}, ensure_ascii=False, indent=2
        ),
        encoding="utf-8",
    )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("model_id", help="Hugging Face model id, e.g. Helsinki-NLP/opus-mt-en-ru")
    parser.add_argument("out_dir", type=Path)
    parser.add_argument("--source", help="Source language code, e.g. en (needed for a full export)")
    parser.add_argument("--target", help="Target language code, e.g. ru (needed for a full export)")
    parser.add_argument("--target-token", help="Target tag for multi-target models, e.g. >>ara<<")
    parser.add_argument(
        "--samples",
        type=Path,
        help="Text file with one sample sentence per line; without it no reference.json is written",
    )
    parser.add_argument("--no-quantize", action="store_true")
    parser.add_argument(
        "--reference-only",
        action="store_true",
        help="Only rewrite reference.json in an existing export (needs --samples)",
    )
    args = parser.parse_args()

    if args.samples and not args.samples.exists():
        sys.exit(f"Samples file not found: {args.samples}")

    if args.reference_only:
        if not args.samples:
            sys.exit("--reference-only needs --samples")
        manifest = json.loads((args.out_dir / "manifest.json").read_text(encoding="utf-8"))
        print(f"== Writing reference translations for {args.model_id}")
        write_reference(args.model_id, args.out_dir, read_samples(args.samples), manifest.get("target_token"))
        return

    if not args.source or not args.target:
        sys.exit("A full export needs --source and --target.")

    print(f"== Checking {args.model_id}")
    check_supported(args.model_id, args.target_token)

    out: Path = args.out_dir
    out.mkdir(parents=True, exist_ok=True)

    print(f"== Exporting {args.model_id} to {out}")
    export_onnx(args.model_id, out)

    if not args.no_quantize:
        print("== Quantizing to int8")
        quantize(out)
        merge(out, "_int8")

    print("== Merging decoders")
    merge(out, "")

    manifest = {"engine": ENGINE_ID, "model_id": args.model_id, "source": args.source, "target": args.target}
    if args.target_token:
        manifest["target_token"] = args.target_token
    (out / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")

    if args.samples:
        print("== Writing reference translations")
        write_reference(args.model_id, out, read_samples(args.samples), args.target_token)
    else:
        print("== No samples: skipping reference.json")
    print(f"== Done: {out}")


if __name__ == "__main__":
    main()
