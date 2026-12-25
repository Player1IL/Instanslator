using System.Text;
using System.Text.Json;
using Microsoft.ML.Tokenizers;

namespace Instanslator.Translation.Marian;

/// <summary>
/// Reproduces Hugging Face's MarianTokenizer: the source text is split into pieces with
/// source.spm, the pieces are mapped to model ids through vocab.json, and &lt;/s&gt; is appended.
/// Decoding maps ids back to pieces and turns the SentencePiece space marker into spaces.
/// Models covering several target languages get their target tag (manifest.json "target_token",
/// e.g. &gt;&gt;ara&lt;&lt;) as the first id, as Hugging Face does for "&gt;&gt;ara&lt;&lt; text".
/// </summary>
public sealed class MarianTokenizer
{
    private const char SpaceMarker = '▁';

    private readonly SentencePieceTokenizer _sourceModel;
    private readonly Dictionary<string, int> _sourceVocab;
    private readonly string[] _targetPieces;
    private readonly HashSet<int> _specialIds;
    private readonly int? _targetTokenId;

    private MarianTokenizer(
        SentencePieceTokenizer sourceModel,
        Dictionary<string, int> sourceVocab,
        string[] targetPieces,
        int unkId,
        int eosId,
        int padId,
        int? targetTokenId)
    {
        _targetTokenId = targetTokenId;
        _sourceModel = sourceModel;
        _sourceVocab = sourceVocab;
        _targetPieces = targetPieces;
        UnkId = unkId;
        EosId = eosId;
        PadId = padId;
        _specialIds = [unkId, eosId, padId];
    }

    public int UnkId { get; }
    public int EosId { get; }
    public int PadId { get; }

    public static MarianTokenizer Load(string modelDir)
    {
        SentencePieceTokenizer sourceModel;
        using (var spm = File.OpenRead(Path.Combine(modelDir, "source.spm")))
        {
            sourceModel = SentencePieceTokenizer.Create(spm, addBeginningOfSentence: false, addEndOfSentence: false);
        }

        var sourceVocab = ReadVocab(Path.Combine(modelDir, "vocab.json"));

        // Models trained with separate vocabularies ship target_vocab.json for the decoder side.
        var targetVocabPath = Path.Combine(modelDir, "target_vocab.json");
        var targetVocab = File.Exists(targetVocabPath) ? ReadVocab(targetVocabPath) : sourceVocab;

        var targetPieces = new string[targetVocab.Values.Max() + 1];
        foreach (var (piece, id) in targetVocab)
        {
            targetPieces[id] = piece;
        }

        var targetToken = ReadTargetToken(modelDir);
        return new MarianTokenizer(
            sourceModel,
            sourceVocab,
            targetPieces,
            unkId: RequireId(sourceVocab, "<unk>"),
            eosId: RequireId(sourceVocab, "</s>"),
            padId: RequireId(sourceVocab, "<pad>"),
            targetTokenId: targetToken is null ? null : RequireId(sourceVocab, targetToken));
    }

    /// <summary>SentencePiece pieces for the text, before mapping to ids (for debugging).</summary>
    public IReadOnlyList<string> Pieces(string text) =>
        _sourceModel.EncodeToTokens(text, out _).Select(t => t.Value).ToList();

    public long[] Encode(string text)
    {
        var pieces = _sourceModel.EncodeToTokens(text, out _);
        int offset = _targetTokenId is null ? 0 : 1;
        var ids = new long[offset + pieces.Count + 1];
        if (_targetTokenId is { } tag)
        {
            ids[0] = tag;
        }

        for (int i = 0; i < pieces.Count; i++)
        {
            ids[offset + i] = _sourceVocab.TryGetValue(pieces[i].Value, out var id) ? id : UnkId;
        }

        ids[^1] = EosId;
        return ids;
    }

    public string Decode(IEnumerable<long> ids)
    {
        var sb = new StringBuilder();
        foreach (var id in ids)
        {
            if (id < 0 || id >= _targetPieces.Length || _specialIds.Contains((int)id))
            {
                continue;
            }

            sb.Append(_targetPieces[id]);
        }

        return sb.Replace(SpaceMarker, ' ').ToString().Trim();
    }

    private static Dictionary<string, int> ReadVocab(string path) =>
        JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path))
        ?? throw new InvalidDataException($"Could not read vocabulary '{path}'.");

    private static string? ReadTargetToken(string modelDir)
    {
        var path = Path.Combine(modelDir, "manifest.json");
        if (!File.Exists(path))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.TryGetProperty("target_token", out var token) && token.ValueKind == JsonValueKind.String
            ? token.GetString()
            : null;
    }

    private static int RequireId(Dictionary<string, int> vocab, string token) =>
        vocab.TryGetValue(token, out var id)
            ? id
            : throw new InvalidDataException($"Vocabulary has no '{token}' token.");
}
