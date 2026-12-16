using System.Diagnostics;
using Instanslator.Core.Translation;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Instanslator.Translation.Marian;

/// <summary>One sentence's translation with Marian-specific details (token ids, timings).</summary>
public sealed record MarianTranslationResult(
    string Text,
    long[] InputIds,
    int OutputTokens,
    TimeSpan EncoderTime,
    TimeSpan TotalTime);

/// <summary>
/// Runs an Opus-MT (Marian) model exported by Hugging Face Optimum:
/// encoder_model.onnx plus decoder_model_merged.onnx (one decoder graph with a
/// use_cache_branch switch, so the first step runs without a KV cache and later steps reuse it).
/// Decoding is greedy. Expects text already normalized by the pipeline.
/// </summary>
public sealed class MarianTranslator : ITranslator
{
    public const string Fp32 = "fp32";
    public const string Int8 = "int8";

    private readonly SessionOptions _sessionOptions;
    private readonly InferenceSession _encoder;
    private readonly InferenceSession _decoder;
    private readonly RunOptions _runOptions = new();
    private readonly string[] _decoderOutputNames;
    private readonly Dictionary<string, int> _decoderOutputIndex;
    private readonly int _logitsIndex;

    private MarianTranslator(
        TranslationModel model,
        string variant,
        SessionOptions sessionOptions,
        InferenceSession encoder,
        InferenceSession decoder)
    {
        Model = model;
        Variant = variant;
        ModelDir = model.Location!;
        _sessionOptions = sessionOptions;
        _encoder = encoder;
        _decoder = decoder;
        Config = MarianConfig.Load(ModelDir);
        Tokenizer = MarianTokenizer.Load(ModelDir);

        if (Tokenizer.EosId != Config.EosTokenId || Tokenizer.PadId != Config.PadTokenId)
        {
            throw new InvalidDataException(
                $"vocab.json and config.json disagree on special tokens " +
                $"(eos {Tokenizer.EosId} vs {Config.EosTokenId}, pad {Tokenizer.PadId} vs {Config.PadTokenId}).");
        }

        ValidateDecoderInputs();
        _decoderOutputNames = [.. _decoder.OutputNames];
        _decoderOutputIndex = _decoderOutputNames
            .Select((name, i) => (name, i))
            .ToDictionary(x => x.name, x => x.i);
        _logitsIndex = _decoderOutputIndex["logits"];
    }

    public TranslationModel Model { get; }

    public TranslatorCapabilities Capabilities => TranslatorCapabilities.None;

    /// <summary>"fp32" or "int8": which set of ONNX files is loaded.</summary>
    public string Variant { get; }

    public string ModelDir { get; }

    public MarianConfig Config { get; }

    public MarianTokenizer Tokenizer { get; }

    /// <summary>Fast prefers int8 weights, Accurate prefers fp32; either falls back to what is present.</summary>
    public static string PickVariant(string modelDir, TranslationQuality quality)
    {
        string[] order = quality == TranslationQuality.Fast ? [Int8, Fp32] : [Fp32, Int8];
        foreach (var variant in order)
        {
            if (File.Exists(Path.Combine(modelDir, $"encoder_model{Suffix(variant)}.onnx")))
            {
                return variant;
            }
        }

        throw new FileNotFoundException($"No encoder_model*.onnx in {modelDir}.");
    }

    public static MarianTranslator Load(TranslationModel model, string variant)
    {
        var modelDir = model.Location ?? throw new ArgumentException($"Model '{model.ModelId}' has no folder.", nameof(model));
        var encoderPath = Path.Combine(modelDir, $"encoder_model{Suffix(variant)}.onnx");
        var decoderPath = Path.Combine(modelDir, $"decoder_model_merged{Suffix(variant)}.onnx");
        foreach (var path in new[] { encoderPath, decoderPath })
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Model file not found: {path}", path);
            }
        }

        var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        InferenceSession? encoder = null;
        InferenceSession? decoder = null;
        try
        {
            encoder = new InferenceSession(encoderPath, options);
            decoder = new InferenceSession(decoderPath, options);
            return new MarianTranslator(model, variant, options, encoder, decoder);
        }
        catch
        {
            decoder?.Dispose();
            encoder?.Dispose();
            options.Dispose();
            throw;
        }
    }

    /// <summary>Runs one short sentence so the first real request doesn't pay one-time setup costs.</summary>
    public void WarmUp() => Translate(Model.Pair.Source == "he" ? "שלום" : "Hello");

    public Task<TranslationResponse> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(
            () =>
            {
                var segments = new List<TranslatedSegment>(request.Segments.Count);
                foreach (var source in request.Segments)
                {
                    var result = Translate(source, cancellationToken: cancellationToken);
                    segments.Add(new TranslatedSegment(source, result.Text, result.TotalTime));
                }

                return new TranslationResponse(Model, segments);
            },
            cancellationToken);

    /// <summary>Translates one sentence. Thread-safe: ONNX Runtime sessions allow concurrent runs.</summary>
    public MarianTranslationResult Translate(string text, int? maxNewTokens = null, CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();

        long[] inputIds = Tokenizer.Encode(text);
        int n = inputIds.Length;
        var attentionMask = new long[n];
        Array.Fill(attentionMask, 1L);
        int limit = Math.Min(Config.MaxLength, maxNewTokens ?? (n * 3) + 10);

        using var idsValue = OrtValue.CreateTensorValueFromMemory(inputIds, [1, n]);
        using var maskValue = OrtValue.CreateTensorValueFromMemory(attentionMask, [1, n]);
        using var encoderOutputs = _encoder.Run(
            _runOptions,
            new Dictionary<string, OrtValue> { ["input_ids"] = idsValue, ["attention_mask"] = maskValue },
            _encoder.OutputNames);
        var encoderTime = timer.Elapsed;
        OrtValue hiddenStates = encoderOutputs[0];

        // The first decoder step takes the no-cache branch; its past inputs just need a valid shape.
        using var emptyPast = OrtValue.CreateAllocatedTensorValue(
            OrtAllocator.DefaultInstance,
            TensorElementType.Float,
            [1, Config.DecoderAttentionHeads, 0, Config.HeadDim]);

        // Pinned one-element buffers, rewritten in place every step.
        var stepIds = new long[1];
        var useCache = new bool[1];
        using var stepIdsValue = OrtValue.CreateTensorValueFromMemory(stepIds, [1, 1]);
        using var useCacheValue = OrtValue.CreateTensorValueFromMemory(useCache, [1]);

        var generated = new List<long>();
        long next = Config.DecoderStartTokenId;

        // Step 1's outputs hold the cross-attention (encoder) keys/values, reused for every later step.
        IDisposableReadOnlyCollection<OrtValue>? firstStep = null;
        IDisposableReadOnlyCollection<OrtValue>? previousStep = null;
        try
        {
            for (int step = 0; step < limit; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stepIds[0] = next;
                useCache[0] = step > 0;

                var inputs = new Dictionary<string, OrtValue>
                {
                    ["input_ids"] = stepIdsValue,
                    ["encoder_attention_mask"] = maskValue,
                    ["encoder_hidden_states"] = hiddenStates,
                    ["use_cache_branch"] = useCacheValue,
                };

                for (int layer = 0; layer < Config.DecoderLayers; layer++)
                {
                    foreach (var kv in (ReadOnlySpan<string>)["key", "value"])
                    {
                        inputs[$"past_key_values.{layer}.decoder.{kv}"] = previousStep is null
                            ? emptyPast
                            : previousStep[_decoderOutputIndex[$"present.{layer}.decoder.{kv}"]];
                        inputs[$"past_key_values.{layer}.encoder.{kv}"] = firstStep is null
                            ? emptyPast
                            : firstStep[_decoderOutputIndex[$"present.{layer}.encoder.{kv}"]];
                    }
                }

                var results = _decoder.Run(_runOptions, inputs, _decoderOutputNames);
                next = ArgMaxLastPosition(results[_logitsIndex]);

                if (firstStep is null)
                {
                    firstStep = results;
                }
                else if (!ReferenceEquals(previousStep, firstStep))
                {
                    previousStep!.Dispose();
                }

                previousStep = results;

                if (next == Config.EosTokenId)
                {
                    break;
                }

                generated.Add(next);
            }
        }
        finally
        {
            if (previousStep is not null && !ReferenceEquals(previousStep, firstStep))
            {
                previousStep.Dispose();
            }

            firstStep?.Dispose();
        }

        return new MarianTranslationResult(
            Tokenizer.Decode(generated),
            inputIds,
            generated.Count,
            encoderTime,
            timer.Elapsed);
    }

    public void Dispose()
    {
        _decoder.Dispose();
        _encoder.Dispose();
        _runOptions.Dispose();
        _sessionOptions.Dispose();
    }

    private static string Suffix(string variant) => variant switch
    {
        Fp32 => "",
        Int8 => "_int8",
        _ => throw new ArgumentException($"Unknown variant '{variant}'. Use {Fp32} or {Int8}.", nameof(variant)),
    };

    /// <summary>Greedy pick over the last position's logits; &lt;pad&gt; is never generated (Marian's bad_words_ids).</summary>
    private long ArgMaxLastPosition(OrtValue logits)
    {
        int vocabSize = (int)logits.GetTensorTypeAndShape().Shape[^1];
        var last = logits.GetTensorDataAsSpan<float>()[^vocabSize..];

        int best = -1;
        float bestScore = float.NegativeInfinity;
        for (int i = 0; i < last.Length; i++)
        {
            if (i != Config.PadTokenId && last[i] > bestScore)
            {
                bestScore = last[i];
                best = i;
            }
        }

        return best;
    }

    private void ValidateDecoderInputs()
    {
        var expected = new List<string> { "input_ids", "encoder_attention_mask", "encoder_hidden_states", "use_cache_branch" };
        for (int layer = 0; layer < Config.DecoderLayers; layer++)
        {
            foreach (var side in new[] { "decoder", "encoder" })
            {
                foreach (var kv in new[] { "key", "value" })
                {
                    expected.Add($"past_key_values.{layer}.{side}.{kv}");
                }
            }
        }

        var actual = _decoder.InputMetadata.Keys.ToHashSet();
        var missing = expected.Where(name => !actual.Contains(name)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidDataException(
                $"The decoder is not an Optimum merged decoder. Missing inputs: {string.Join(", ", missing.Take(5))}. " +
                $"It has: {string.Join(", ", actual.Take(10))}.");
        }
    }
}
