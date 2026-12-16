using System.Text.Json;

namespace Instanslator.Translation.Marian;

/// <summary>The parts of a Marian model's config.json that generation needs.</summary>
public sealed record MarianConfig(
    int DecoderStartTokenId,
    int EosTokenId,
    int PadTokenId,
    int DecoderLayers,
    int DecoderAttentionHeads,
    int DModel,
    int MaxLength)
{
    public int HeadDim => DModel / DecoderAttentionHeads;

    public static MarianConfig Load(string modelDir)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(modelDir, "config.json")));
        var root = doc.RootElement;

        int Get(string name, int? fallback = null) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
                ? v.GetInt32()
                : fallback ?? throw new InvalidDataException($"config.json is missing '{name}'.");

        int pad = Get("pad_token_id");
        return new MarianConfig(
            DecoderStartTokenId: Get("decoder_start_token_id", pad),
            EosTokenId: Get("eos_token_id"),
            PadTokenId: pad,
            DecoderLayers: Get("decoder_layers"),
            DecoderAttentionHeads: Get("decoder_attention_heads"),
            DModel: Get("d_model"),
            MaxLength: Get("max_length", 512));
    }
}
