using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace IncidentPrism.Application.Knowledge;

public static partial class KnowledgeText
{
    [GeneratedRegex(@"^#{1,6}[ \t]+(.+?)\s*#*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Heading();
    [GeneratedRegex(@"(?<![a-z0-9])-[0-9]+|[a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    public static string Validate(string? markdown)
    {
        if (markdown is null || markdown.Length is < 1 or > 40_000)
            throw new KnowledgeException(400, "Markdown must contain 1 to 40,000 characters.");
        markdown = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (markdown.Length == 0 || markdown.Contains('\uFFFD') || markdown.EnumerateRunes().Any(rune =>
                Rune.IsControl(rune) && rune.Value is not (9 or 10)))
            throw new KnowledgeException(400, "Use valid UTF-8 Markdown with printable text.");
        if (markdown.Split('\n').Any(line => line.Length > 2000 || Heading().Match(line) is { Success: true } match &&
                match.Groups[1].Value.Length > 160))
            throw new KnowledgeException(400, "Keep headings within 160 characters and lines within 2,000.");
        return markdown;
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static IReadOnlyList<KnowledgeChunk> Chunk(string markdown, int size, int overlap)
    {
        size = Math.Clamp(size, 300, 1600);
        overlap = Math.Clamp(overlap, 0, size / 4);
        var result = new List<KnowledgeChunk>();
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        var heading = "Overview";
        var section = new StringBuilder();
        string? fence = null;
        foreach (var line in markdown.Split('\n'))
        {
            var trimmed = line.TrimStart();
            var marker = trimmed.StartsWith("```", StringComparison.Ordinal) ? "```" : trimmed.StartsWith("~~~", StringComparison.Ordinal) ? "~~~" : null;
            if (marker is not null) fence = fence is null ? marker : fence == marker ? null : fence;
            var match = Heading().Match(line);
            if (fence is null && match.Success)
            {
                Flush();
                heading = match.Groups[1].Value.Trim();
            }
            else section.AppendLine(line);
        }
        Flush();
        if (result.Count == 0) throw new KnowledgeException(400, "Include text under a heading or in the overview.");
        if (result.Count > 200) throw new KnowledgeException(400, "This version exceeds 200 chunks.");
        return result;

        void Flush()
        {
            var text = section.ToString().ReplaceLineEndings("\n").Trim();
            section.Clear();
            for (var offset = 0; offset < text.Length;)
            {
                var end = Math.Min(offset + size, text.Length);
                if (end < text.Length)
                {
                    var line = text.LastIndexOf('\n', end, end - offset);
                    if (line > offset + size / 2) end = line;
                    else
                    {
                        var space = text.LastIndexOf(' ', end, end - offset);
                        if (space > offset + size / 2) end = space;
                    }
                    if (char.IsLowSurrogate(text[end])) end--;
                }
                var content = text[offset..end].Trim();
                var hash = Hash(content);
                if (content.Length > 0 && hashes.Add(hash)) result.Add(new(heading, content, hash));
                if (end == text.Length) break;
                offset = end - overlap;
                if (char.IsLowSurrogate(text[offset])) offset++;
            }
        }
    }

    public static string[] Terms(string text) => Word().Matches(text.ToLowerInvariant()).Select(item => item.Value)
        .Where(item => item.Length is >= 2 and <= 48).Distinct().Take(32).ToArray();

    public static double Lexical(string[] query, string text)
    {
        var weight = 0;
        var matched = 0;
        foreach (var term in query)
        {
            var value = Weight(term);
            weight += value;
            if (text.Contains(" " + term + " ", StringComparison.Ordinal)) matched += value;
        }
        return weight == 0 ? 0 : matched / (double)weight;
    }

    public static int Weight(string term) => term.Any(char.IsAsciiDigit) ? 3 : 1;

    public static byte[] Encode(float[] vector, int dimensions)
    {
        if (vector.Length != dimensions || vector.Any(value => !float.IsFinite(value)) ||
            vector.All(value => value == 0)) throw new KnowledgeException(503, "Embedding vector failed validation.");
        var bytes = new byte[dimensions * 4];
        for (var i = 0; i < vector.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), vector[i]);
        return bytes;
    }

    public static double Cosine(float[] query, byte[] stored)
    {
        if (stored.Length != query.Length * 4) return 0;
        double dot = 0, left = 0, right = 0;
        for (var i = 0; i < query.Length; i++)
        {
            var a = (double)query[i];
            var b = (double)BinaryPrimitives.ReadSingleLittleEndian(stored.AsSpan(i * 4, 4));
            if (!double.IsFinite(a) || !double.IsFinite(b)) return 0;
            dot += a * b; left += a * a; right += b * b;
        }
        return left > 0 && right > 0 ? Math.Clamp(dot / Math.Sqrt(left * right), -1, 1) : 0;
    }
}
