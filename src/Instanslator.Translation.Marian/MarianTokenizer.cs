using System.Text;
using System.Text.Json;
using Microsoft.ML.Tokenizers;

namespace Instanslator.Translation.Marian;

/// <summary>
/// Reproduces Hugging Face's MarianTokenizer: the source text is split into pieces with
/// source.spm, the pieces are mapped to model ids through vocab.json, and &lt;/s&gt; is appended.
/// Decoding maps ids back to pieces and turns the SentencePiece space marker into spaces.
/// </summary>
public sealed class MarianTokenizer
{
    private const char SpaceMarker = '▁';

    private readonly SentencePieceTokenizer _sourceModel;
    private readonly Dictionary<string, int> _sourceVocab;
    private readonly string[] _targetPieces;
    private readonly HashSet<int> _specialIds;

    private MarianTokenizer(
        SentencePieceTokenizer sourceModel,
        Dictionary<string, int> sourceVocab,
        string[] targetPieces,
        int unkId,
        int eosId,
        int padId)
    {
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

        return new MarianTokenizer(
            sourceModel,
            sourceVocab,
            targetPieces,
            unkId: RequireId(sourceVocab, "<unk>"),
            eosId: RequireId(sourceVocab, "</s>"),
            padId: RequireId(sourceVocab, "<pad>"));
    }

    /// <summary>SentencePiece pieces for the text, before mapping to ids (for debugging).</summary>
    public IReadOnlyList<string> Pieces(string text) =>
        _sourceModel.EncodeToTokens(text, out _).Select(t => t.Value).ToList();

    public long[] Encode(string text)
    {
        var pieces = _sourceModel.EncodeToTokens(text, out _);
        var ids = new long[pieces.Count + 1];
        for (int i = 0; i < pieces.Count; i++)
        {
            ids[i] = _sourceVocab.TryGetValue(pieces[i].Value, out var id) ? id : UnkId;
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

    private static int RequireId(Dictionary<string, int> vocab, string token) =>
        vocab.TryGetValue(token, out var id)
            ? id
            : throw new InvalidDataException($"Vocabulary has no '{token}' token.");
}
