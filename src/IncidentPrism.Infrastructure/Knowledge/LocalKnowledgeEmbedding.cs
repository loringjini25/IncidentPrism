using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using IncidentPrism.Application.Knowledge;

namespace IncidentPrism.Infrastructure.Knowledge;

public sealed class LocalKnowledgeEmbedding : IKnowledgeEmbedding
{
    public const string Default = "hash-v1";
    public EmbeddingModel Model(string id) => id switch
    {
        Default => new("local-fixture", Default, 128),
        "hash-v2" => new("local-fixture", "hash-v2", 192),
        _ => throw new KnowledgeException(400, "Unknown embedding model.")
    };

    public Task<EmbeddingBatch> EmbedAsync(EmbeddingModel model, IReadOnlyList<string> text, CancellationToken token)
    {
        if (model != Model(model.Id) || text.Count > 200) throw new KnowledgeException(400, "Invalid embedding batch.");
        var output = new List<float[]>(text.Count);
        foreach (var value in text)
        {
            token.ThrowIfCancellationRequested();
            var vector = new float[model.Dimensions];
            foreach (var term in KnowledgeText.Terms(value))
            {
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes(model.Id + ":" + term));
                var bin = (int)(BinaryPrimitives.ReadUInt32LittleEndian(hash) % (uint)vector.Length);
                vector[bin] += term.Any(char.IsAsciiDigit) ? 2 : 1;
            }
            if (vector.All(item => item == 0)) vector[0] = 1;
            output.Add(vector);
        }
        return Task.FromResult(new EmbeddingBatch(output));
    }
}
