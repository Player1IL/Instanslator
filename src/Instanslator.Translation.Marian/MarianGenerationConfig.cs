using System.Text.Json;

namespace Instanslator.Translation.Marian;

/// <summary>When beam search stops, as in Hugging Face's <c>early_stopping</c>.</summary>
public enum EarlyStopping
{
    /// <summary>Stop when no running beam is likely to beat the finished ones (the default).</summary>
    Heuristic,

    /// <summary>Stop as soon as there are as many finished candidates as beams.</summary>
    WhenFull,

    /// <summary>Only stop when no running beam can possibly beat the finished ones.</summary>
    Never,
}

/// <summary>
/// The decoding settings from a model's generation_config.json, applied the way Hugging Face's
/// <c>generate()</c> applies them, so our output matches the reference token for token.
/// </summary>
public sealed record MarianGenerationConfig(
    int NumBeams,
    double LengthPenalty,
    EarlyStopping EarlyStopping,
    bool RenormalizeLogits,
    IReadOnlySet<int> BadTokenIds)
{
    public const string FileName = "generation_config.json";

    /// <summary>Hugging Face's defaults, used when the model has no generation_config.json.</summary>
    public static MarianGenerationConfig Default(int padTokenId) => new(1, 1.0, EarlyStopping.Heuristic, false, new HashSet<int> { padTokenId });

    /// <remarks>
    /// &lt;pad&gt; is always banned: Marian lists it in bad_words_ids, and generating it would never
    /// be meaningful. Multi-token bad word sequences are not supported and are ignored.
    /// </remarks>
    public static MarianGenerationConfig Load(string modelDir, int padTokenId)
    {
        var path = Path.Combine(modelDir, FileName);
        if (!File.Exists(path))
        {
            return Default(padTokenId);
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        var bad = new HashSet<int> { padTokenId };
        if (root.TryGetProperty("bad_words_ids", out var badWords) && badWords.ValueKind == JsonValueKind.Array)
        {
            foreach (var sequence in badWords.EnumerateArray())
            {
                if (sequence.ValueKind == JsonValueKind.Array && sequence.GetArrayLength() == 1)
                {
                    bad.Add(sequence[0].GetInt32());
                }
            }
        }

        var earlyStopping = EarlyStopping.Heuristic;
        if (root.TryGetProperty("early_stopping", out var es))
        {
            earlyStopping = es.ValueKind switch
            {
                JsonValueKind.True => EarlyStopping.WhenFull,
                JsonValueKind.String when es.GetString() == "never" => EarlyStopping.Never,
                _ => EarlyStopping.Heuristic,
            };
        }

        return new MarianGenerationConfig(
            NumBeams: root.TryGetProperty("num_beams", out var beams) && beams.ValueKind == JsonValueKind.Number ? Math.Max(1, beams.GetInt32()) : 1,
            LengthPenalty: root.TryGetProperty("length_penalty", out var lp) && lp.ValueKind == JsonValueKind.Number ? lp.GetDouble() : 1.0,
            EarlyStopping: earlyStopping,
            RenormalizeLogits: root.TryGetProperty("renormalize_logits", out var rn) && rn.ValueKind == JsonValueKind.True,
            BadTokenIds: bad);
    }
}
