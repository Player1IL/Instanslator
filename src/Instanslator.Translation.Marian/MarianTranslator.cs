using System.Diagnostics;
using Instanslator.Core.Translation;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.Numerics.Tensors;

namespace Instanslator.Translation.Marian;

/// <summary>One sentence's translation with Marian-specific details (token ids, timings).</summary>
public sealed record MarianTranslationResult(
    string Text,
    long[] InputIds,
    int OutputTokens,
    int Beams,
    TimeSpan EncoderTime,
    TimeSpan TotalTime);

/// <summary>
/// Runs an Opus-MT (Marian) model exported by Hugging Face Optimum:
/// encoder_model.onnx plus decoder_model_merged.onnx (one decoder graph with a
/// use_cache_branch switch, so the first step runs without a KV cache and later steps reuse it).
/// </summary>
/// <remarks>
/// Decoding follows the model's generation_config.json the way Hugging Face's <c>generate()</c>
/// does: beam search with its num_beams (4 for Opus-MT), or greedy with one beam. Beam search
/// finds noticeably better wording ("fecal occult blood test" rather than greedy's "latent blood
/// test in the stool") for about twice the decoding time. Expects text already normalized.
/// </remarks>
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

    // Later beam-search steps only need the logits and the growing self-attention cache; asking
    // for just those skips copying the (unchanging) cross-attention cache out every step.
    private readonly string[] _cachedStepOutputNames;

    private MarianTranslator(
        TranslationModel model,
        string variant,
        int? numBeams,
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
        Generation = MarianGenerationConfig.Load(ModelDir, Config.PadTokenId);
        NumBeams = Math.Max(1, numBeams ?? Generation.NumBeams);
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
        _cachedStepOutputNames =
        [
            "logits",
            .. Enumerable.Range(0, Config.DecoderLayers).SelectMany(l => new[] { $"present.{l}.decoder.key", $"present.{l}.decoder.value" }),
        ];
    }

    public TranslationModel Model { get; }

    public TranslatorCapabilities Capabilities => TranslatorCapabilities.None;

    /// <summary>"fp32" or "int8": which set of ONNX files is loaded.</summary>
    public string Variant { get; }

    public string ModelDir { get; }

    public MarianConfig Config { get; }

    public MarianGenerationConfig Generation { get; }

    /// <summary>Beams used when <see cref="Translate"/> is not told otherwise; 1 means greedy.</summary>
    public int NumBeams { get; }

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

    /// <param name="numBeams">Beam count; null uses the model's generation_config.json (4 for Opus-MT), 1 is greedy.</param>
    public static MarianTranslator Load(TranslationModel model, string variant, int? numBeams = null)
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
            return new MarianTranslator(model, variant, numBeams, options, encoder, decoder);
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
    /// <param name="numBeams">Overrides <see cref="NumBeams"/> for this call; 1 is greedy.</param>
    public MarianTranslationResult Translate(
        string text,
        int? maxNewTokens = null,
        CancellationToken cancellationToken = default,
        int? numBeams = null)
    {
        var timer = Stopwatch.StartNew();
        int beams = Math.Max(1, numBeams ?? NumBeams);

        long[] inputIds = Tokenizer.Encode(text);
        int n = inputIds.Length;
        var attentionMask = new long[n];
        Array.Fill(attentionMask, 1L);
        int limit = Math.Min(Config.MaxLength - 1, maxNewTokens ?? (n * 3) + 10);

        using var idsValue = OrtValue.CreateTensorValueFromMemory(inputIds, [1, n]);
        using var maskValue = OrtValue.CreateTensorValueFromMemory(attentionMask, [1, n]);
        using var encoderOutputs = _encoder.Run(
            _runOptions,
            new Dictionary<string, OrtValue> { ["input_ids"] = idsValue, ["attention_mask"] = maskValue },
            _encoder.OutputNames);
        var encoderTime = timer.Elapsed;

        var encoder = new EncoderState(encoderOutputs[0], maskValue, n);
        var generated = beams == 1
            ? DecodeGreedy(encoder, limit, cancellationToken)
            : DecodeBeamSearch(encoder, limit, beams, cancellationToken);

        return new MarianTranslationResult(
            Tokenizer.Decode(generated),
            inputIds,
            generated.Count,
            beams,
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

    // ── Greedy ──────────────────────────────────────────────────────────────────────────

    private List<long> DecodeGreedy(EncoderState encoder, int limit, CancellationToken cancellationToken)
    {
        using var emptyPast = EmptyPast();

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

                var inputs = DecoderInputs(stepIdsValue, encoder.Mask, encoder.HiddenStates, useCacheValue);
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
                next = ArgMax(results[_logitsIndex].GetTensorDataAsSpan<float>());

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

        return generated;
    }

    /// <summary>Greedy pick over one position's logits, never choosing a banned token (&lt;pad&gt;).</summary>
    private long ArgMax(ReadOnlySpan<float> logits)
    {
        int best = -1;
        float bestScore = float.NegativeInfinity;
        for (int i = 0; i < logits.Length; i++)
        {
            if (logits[i] > bestScore && !Generation.BadTokenIds.Contains(i))
            {
                bestScore = logits[i];
                best = i;
            }
        }

        return best;
    }

    // ── Beam search ─────────────────────────────────────────────────────────────────────

    private sealed record Hypothesis(List<long> Tokens, float Score);

    private readonly record struct Candidate(float Score, int Beam, int Token);

    /// <summary>
    /// Beam search as in Hugging Face transformers' <c>_beam_search</c> (4.5x), so results match
    /// the reference exactly:
    /// <list type="number">
    /// <item>Score every continuation of every running beam: running log-probability plus the
    /// token's log-probability (banned tokens excluded, renormalized when configured).</item>
    /// <item>Keep the best 2×beams continuations. Those ending in end-of-sentence and ranked
    /// within the first <c>beams</c> become finished hypotheses, scored by log-probability ÷
    /// length^length_penalty; the best <c>beams</c> that didn't end keep running.</item>
    /// <item>Stop once all beams' worth of hypotheses are finished and the best running beam
    /// (normalized by its current length) can't beat the worst of them.</item>
    /// </list>
    /// The first step runs one row (all beams start identical); later steps run all beams as one
    /// batch, with each beam's self-attention cache reordered to follow the beam it came from.
    /// </summary>
    private List<long> DecodeBeamSearch(EncoderState encoder, int limit, int beams, CancellationToken cancellationToken)
    {
        int maxLength = limit + 1; // Hugging Face's max_length counts the decoder start token
        int keep = 2 * beams;
        var gen = Generation;
        var stepValues = new List<OrtValue>();     // inputs owned by the current step
        var persistentValues = new List<OrtValue>(); // expanded encoder state, reused every step

        var running = new List<Hypothesis> { new([], 0f) };
        var finished = new List<Hypothesis>();
        bool improvementPossible = true;
        bool[]? banned = null;
        float[]? scratch = null;

        IDisposableReadOnlyCollection<OrtValue>? results = null;
        Dictionary<string, OrtValue>? encoderPast = null;
        OrtValue? batchMask = null, batchHidden = null;
        float[][] decoderPast = []; // per layer × (key, value), rows = running beams
        int pastLength = 0;

        try
        {
            using var emptyPast = EmptyPast();
            for (int step = 0; step < limit; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int rows = running.Count;
                bool first = step == 0;

                // ── Run the decoder for every running beam.
                var ids = new long[rows];
                for (int r = 0; r < rows; r++)
                {
                    ids[r] = first ? Config.DecoderStartTokenId : running[r].Tokens[^1];
                }

                var idsValue = Track(OrtValue.CreateTensorValueFromMemory(ids, [rows, 1]), stepValues);
                var useCacheValue = Track(OrtValue.CreateTensorValueFromMemory(new[] { !first }, [1]), stepValues);
                var inputs = DecoderInputs(
                    idsValue,
                    first ? encoder.Mask : batchMask!,
                    first ? encoder.HiddenStates : batchHidden!,
                    useCacheValue);

                long[] pastShape = [rows, Config.DecoderAttentionHeads, pastLength, Config.HeadDim];
                for (int layer = 0; layer < Config.DecoderLayers; layer++)
                {
                    for (int kv = 0; kv < 2; kv++)
                    {
                        string name = kv == 0 ? "key" : "value";
                        inputs[$"past_key_values.{layer}.decoder.{name}"] = first
                            ? emptyPast
                            : Track(OrtValue.CreateTensorValueFromMemory(decoderPast[(layer * 2) + kv], pastShape), stepValues);
                        inputs[$"past_key_values.{layer}.encoder.{name}"] = first
                            ? emptyPast
                            : encoderPast![$"{layer}.{name}"];
                    }
                }

                string[] outputNames = first ? _decoderOutputNames : _cachedStepOutputNames;
                results?.Dispose();
                results = _decoder.Run(_runOptions, inputs, outputNames);
                var outputIndex = first ? _decoderOutputIndex : null;
                int Index(string name) => outputIndex?[name] ?? Array.IndexOf(outputNames, name);

                foreach (var value in stepValues)
                {
                    value.Dispose();
                }

                stepValues.Clear();

                // ── Score continuations and keep the best 2×beams.
                int curLen = step + 1; // tokens in the sequence so far, decoder start included
                bool forceEos = curLen == maxLength - 1;
                var logits = results[Index("logits")].GetTensorDataAsSpan<float>();
                int vocab = logits.Length / rows;
                var top = new Candidate[keep];
                int topCount = 0;
                banned ??= BannedMask(vocab);
                scratch ??= new float[vocab];
                var rowBest = new int[keep];
                for (int r = 0; r < rows; r++)
                {
                    if (forceEos)
                    {
                        // Only end-of-sentence is allowed, with log-probability 0.
                        InsertSorted(top, ref topCount, new Candidate(running[r].Score, r, Config.EosTokenId));
                        continue;
                    }

                    // A row's share of the overall top 2×beams can only come from its own top
                    // 2×beams tokens (same normalizer and running score for the whole row), so only
                    // those get scored instead of the whole vocabulary.
                    var row = logits.Slice(r * vocab, vocab);
                    float normalizer = LogSumExp(row, gen.RenormalizeLogits ? banned : null, scratch);
                    int found = TopTokens(row, banned, rowBest);
                    for (int i = 0; i < found; i++)
                    {
                        int token = rowBest[i];
                        float score = row[token] - normalizer + running[r].Score;
                        if (topCount < keep || score > top[topCount - 1].Score)
                        {
                            InsertSorted(top, ref topCount, new Candidate(score, r, token));
                        }
                    }
                }

                // A continuation is done when it ends the sentence or reaches the length limit.
                var done = new bool[topCount];
                bool allDone = true;
                for (int k = 0; k < topCount; k++)
                {
                    done[k] = top[k].Token == Config.EosTokenId || curLen + 1 >= maxLength;
                    allDone &= done[k];
                }

                // ── Finished hypotheses: ended continuations ranked within the first `beams`.
                bool full = finished.Count >= beams && gen.EarlyStopping == EarlyStopping.WhenFull;
                if (improvementPossible && !full)
                {
                    for (int k = 0; k < Math.Min(beams, topCount); k++)
                    {
                        if (done[k])
                        {
                            var tokens = new List<long>(running[top[k].Beam].Tokens);
                            if (top[k].Token != Config.EosTokenId)
                            {
                                tokens.Add(top[k].Token);
                            }

                            float score = top[k].Score / (float)Math.Pow(curLen, gen.LengthPenalty);
                            finished.Add(new Hypothesis(tokens, score));
                        }
                    }

                    finished.Sort((a, b) => b.Score.CompareTo(a.Score));
                    if (finished.Count > beams)
                    {
                        finished.RemoveRange(beams, finished.Count - beams);
                    }
                }

                // ── Next running beams: the best continuations that didn't end.
                var next = Enumerable.Range(0, topCount)
                    .Select(k => (k, adjusted: done[k] ? top[k].Score - 1e9f : top[k].Score))
                    .OrderByDescending(x => x.adjusted)
                    .Take(beams)
                    .ToList();

                if (allDone || next.Count == 0)
                {
                    break;
                }

                var origins = next.Select(x => top[x.k].Beam).ToArray();
                running = [.. next.Select(x => new Hypothesis([.. running[top[x.k].Beam].Tokens, top[x.k].Token], x.adjusted))];

                // ── Caches for the next step, following each beam's origin.
                if (first)
                {
                    (encoderPast, batchMask, batchHidden) = ExpandEncoderState(results, encoder, beams, persistentValues);
                }

                pastLength++;
                decoderPast = new float[Config.DecoderLayers * 2][];
                for (int layer = 0; layer < Config.DecoderLayers; layer++)
                {
                    for (int kv = 0; kv < 2; kv++)
                    {
                        var present = results[Index($"present.{layer}.decoder.{(kv == 0 ? "key" : "value")}")].GetTensorDataAsSpan<float>();
                        decoderPast[(layer * 2) + kv] = GatherRows(present, rows, origins);
                    }
                }

                // ── Stop when no running beam can beat the finished ones.
                if (finished.Count >= beams)
                {
                    double length = gen.EarlyStopping == EarlyStopping.Never && gen.LengthPenalty > 0 ? maxLength - 1 : curLen;
                    float bestPossible = running[0].Score / (float)Math.Pow(length, gen.LengthPenalty);
                    improvementPossible &= bestPossible > finished[^1].Score;
                }

                if (!improvementPossible || (finished.Count >= beams && gen.EarlyStopping == EarlyStopping.WhenFull))
                {
                    break;
                }
            }
        }
        finally
        {
            results?.Dispose();
            foreach (var value in stepValues.Concat(persistentValues))
            {
                value.Dispose();
            }
        }

        return finished.Count > 0 ? finished[0].Tokens : running[0].Tokens;
    }

    /// <summary>
    /// After the first step: the cross-attention cache, encoder output and mask repeated once per
    /// beam (they are the same for every beam and never change).
    /// </summary>
    private (Dictionary<string, OrtValue> EncoderPast, OrtValue Mask, OrtValue Hidden) ExpandEncoderState(
        IDisposableReadOnlyCollection<OrtValue> firstStep,
        EncoderState encoder,
        int beams,
        List<OrtValue> owner)
    {
        var past = new Dictionary<string, OrtValue>();
        long[] pastShape = [beams, Config.DecoderAttentionHeads, encoder.Length, Config.HeadDim];
        for (int layer = 0; layer < Config.DecoderLayers; layer++)
        {
            foreach (var name in (ReadOnlySpan<string>)["key", "value"])
            {
                var single = firstStep[_decoderOutputIndex[$"present.{layer}.encoder.{name}"]].GetTensorDataAsSpan<float>();
                past[$"{layer}.{name}"] = Track(OrtValue.CreateTensorValueFromMemory(Repeat(single, beams), pastShape), owner);
            }
        }

        var mask = new long[beams * encoder.Length];
        Array.Fill(mask, 1L);
        var hidden = encoder.HiddenStates.GetTensorDataAsSpan<float>();
        return (
            past,
            Track(OrtValue.CreateTensorValueFromMemory(mask, [beams, encoder.Length]), owner),
            Track(OrtValue.CreateTensorValueFromMemory(Repeat(hidden, beams), [beams, encoder.Length, Config.DModel]), owner));
    }

    private static float[] Repeat(ReadOnlySpan<float> block, int times)
    {
        var result = new float[block.Length * times];
        for (int i = 0; i < times; i++)
        {
            block.CopyTo(result.AsSpan(i * block.Length));
        }

        return result;
    }

    /// <summary>Builds a [beams, …] tensor whose row j is row origins[j] of a [rows, …] tensor.</summary>
    private static float[] GatherRows(ReadOnlySpan<float> source, int rows, int[] origins)
    {
        int rowSize = source.Length / rows;
        var result = new float[rowSize * origins.Length];
        for (int j = 0; j < origins.Length; j++)
        {
            source.Slice(origins[j] * rowSize, rowSize).CopyTo(result.AsSpan(j * rowSize));
        }

        return result;
    }

    private bool[] BannedMask(int vocab)
    {
        var mask = new bool[vocab];
        foreach (var id in Generation.BadTokenIds.Where(id => id >= 0 && id < vocab))
        {
            mask[id] = true;
        }

        return mask;
    }

    /// <summary>
    /// log Σ exp(logits): the log-softmax normalizer, leaving out <paramref name="exclude"/>d tokens
    /// when given. Vectorized; <paramref name="scratch"/> is a vocabulary-sized work buffer.
    /// </summary>
    private float LogSumExp(ReadOnlySpan<float> logits, bool[]? exclude, float[] scratch)
    {
        float max = TensorPrimitives.Max(logits);
        var exps = scratch.AsSpan(0, logits.Length);
        TensorPrimitives.Subtract(logits, max, exps);
        TensorPrimitives.Exp(exps, exps);
        float sum = TensorPrimitives.Sum(exps);
        if (exclude is null)
        {
            return max + MathF.Log(sum);
        }

        float excluded = 0;
        foreach (var id in Generation.BadTokenIds)
        {
            if (id >= 0 && id < logits.Length)
            {
                excluded += exps[id];
            }
        }

        // If an excluded token dominated, subtracting would lose precision: redo it exactly.
        if (excluded > sum * 0.5f)
        {
            float allowedMax = float.NegativeInfinity;
            for (int i = 0; i < logits.Length; i++)
            {
                if (!exclude[i] && logits[i] > allowedMax)
                {
                    allowedMax = logits[i];
                }
            }

            float allowedSum = 0;
            for (int i = 0; i < logits.Length; i++)
            {
                if (!exclude[i])
                {
                    allowedSum += MathF.Exp(logits[i] - allowedMax);
                }
            }

            return allowedMax + MathF.Log(allowedSum);
        }

        return max + MathF.Log(sum - excluded);
    }

    /// <summary>
    /// Fills <paramref name="best"/> with the indexes of the highest logits (banned tokens skipped),
    /// in ascending index order; returns how many were found.
    /// </summary>
    private static int TopTokens(ReadOnlySpan<float> logits, bool[] banned, int[] best)
    {
        int k = best.Length;
        Span<float> values = stackalloc float[k];
        int count = 0;
        float floor = float.NegativeInfinity; // smallest kept value once full
        for (int i = 0; i < logits.Length; i++)
        {
            float v = logits[i];
            if ((count < k || v > floor) && !banned[i])
            {
                // Insert in descending order of value.
                int pos = count < k ? count++ : k - 1;
                while (pos > 0 && values[pos - 1] < v)
                {
                    values[pos] = values[pos - 1];
                    best[pos] = best[pos - 1];
                    pos--;
                }

                values[pos] = v;
                best[pos] = i;
                if (count == k)
                {
                    floor = values[k - 1];
                }
            }
        }

        // Ascending token order, so ties resolve as a full scan would.
        Array.Sort(best, 0, count);
        return count;
    }
    /// <summary>Inserts into a descending array of fixed capacity, dropping the lowest when full. Equal scores keep arrival order.</summary>
    private static void InsertSorted(Candidate[] top, ref int count, Candidate candidate)
    {
        int position = count < top.Length ? count : top.Length - 1;
        while (position > 0 && top[position - 1].Score < candidate.Score)
        {
            if (position < top.Length)
            {
                top[position] = top[position - 1];
            }

            position--;
        }

        top[position] = candidate;
        if (count < top.Length)
        {
            count++;
        }
    }

    // ── Shared ──────────────────────────────────────────────────────────────────────────

    private readonly record struct EncoderState(OrtValue HiddenStates, OrtValue Mask, int Length);

    /// <summary>Stand-in for the past inputs on the first step, which takes the no-cache branch; only the shape matters.</summary>
    private OrtValue EmptyPast() => OrtValue.CreateAllocatedTensorValue(
        OrtAllocator.DefaultInstance,
        TensorElementType.Float,
        [1, Config.DecoderAttentionHeads, 0, Config.HeadDim]);

    private static Dictionary<string, OrtValue> DecoderInputs(OrtValue ids, OrtValue mask, OrtValue hidden, OrtValue useCache) => new()
    {
        ["input_ids"] = ids,
        ["encoder_attention_mask"] = mask,
        ["encoder_hidden_states"] = hidden,
        ["use_cache_branch"] = useCache,
    };

    private static OrtValue Track(OrtValue value, List<OrtValue> owner)
    {
        owner.Add(value);
        return value;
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
