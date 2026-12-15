using System.Text.RegularExpressions;
using Crm.AI.ControlPlane;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Knowledge;

// RAG pipeline: ingest (chunk) -> embed -> filter (metadata) -> hybrid search -> fuse -> rerank.

public sealed record Chunk(string Id, PolicyDocument Document, string Text);
public sealed record RetrievedChunk(string ChunkId, string DocumentId, string Title, string Text, bool Effective,
    int KeywordScore, double VectorScore, double FusedScore, double RerankScore);
public sealed record RetrievalResult(IReadOnlyList<PolicyDocument> Documents, IReadOnlyList<RetrievedChunk> Chunks, bool DateFilter);

public interface IEmbedder { float[] Embed(string text); }

/// <summary>
/// OFFLINE STAND-IN for an embedding model: hashed character trigrams. It measures spelling overlap,
/// not meaning. Replace with a real embedding model and a vector index in production.
/// </summary>
public sealed class HashingEmbedder : IEmbedder
{
    public float[] Embed(string text)
    {
        var v = new float[256];
        foreach (var word in Text.Words(text))
            for (var i = 0; i + 3 <= word.Length; i++)
                v[(word[i] * 961 + word[i + 1] * 31 + word[i + 2]) % v.Length]++;
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        return norm == 0 ? v : v.Select(x => x / norm).ToArray();
    }
}

public static class Text
{
    public static HashSet<string> Words(string s) => Regex.Matches(s.ToLowerInvariant(), "[a-z]{4,}").Select(m => m.Value).ToHashSet();
}

/// <summary>Ingestion: one chunk per sentence, keeping the document title and metadata with each chunk.</summary>
public static class Chunker
{
    public static IEnumerable<Chunk> Split(PolicyDocument d) =>
        Regex.Split(d.Text, @"(?<=\.)\s+").Where(s => s.Length > 0).Select((s, i) => new Chunk($"{d.Id}#{i + 1}", d, s));
}

/// <summary>
/// The lesson: RELEVANCE IS NOT AUTHORITY. The metadata filter, not the ranking, removes the retired policy.
/// </summary>
public sealed class KnowledgeRetriever(ICrmStore store, IEmbedder embedder, AiSettings settings, IClock clock)
{
    public async Task<RetrievalResult> SearchAsync(string query, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Knowledge", "retrieve policy_store", "retrieval");

        var chunks = (await store.PoliciesAsync(ct))
            .Where(d => !settings.FilterByEffectiveDate || d.IsEffective(clock.Today))   // metadata filter FIRST
            .SelectMany(Chunker.Split).ToList();

        var words = Text.Words(query);
        var vector = embedder.Embed(query);
        var scored = chunks.Select(c => new
        {
            Chunk = c,
            Keyword = Text.Words(c.Document.Title + " " + c.Text).Count(words.Contains),
            Vector = (double)embedder.Embed(c.Document.Title + " " + c.Text).Zip(vector, (a, b) => a * b).Sum()
        }).ToList();

        // Reciprocal rank fusion of the keyword ranking and the vector ranking.
        var byKeyword = scored.OrderByDescending(x => x.Keyword).Select(x => x.Chunk.Id).ToList();
        var byVector = scored.OrderByDescending(x => x.Vector).Select(x => x.Chunk.Id).ToList();

        var ranked = scored.Where(x => x.Keyword > 0).Select(x =>
        {
            var fused = 1.0 / (60 + byKeyword.IndexOf(x.Chunk.Id)) + 1.0 / (60 + byVector.IndexOf(x.Chunk.Id));
            var rerank = words.Count == 0 ? 0 : (double)x.Keyword / words.Count + x.Vector;   // stand-in for a cross-encoder
            return new RetrievedChunk(x.Chunk.Id, x.Chunk.Document.Id, x.Chunk.Document.Title, x.Chunk.Text,
                x.Chunk.Document.IsEffective(clock.Today), x.Keyword, Math.Round(x.Vector, 3), Math.Round(fused, 4), Math.Round(rerank, 3));
        }).OrderByDescending(r => r.RerankScore).ThenByDescending(r => r.FusedScore).ToList();

        var documents = ranked.Select(r => r.DocumentId).Distinct().Take(settings.RetrievalTopK)
            .Select(id => chunks.First(c => c.Document.Id == id).Document).ToList();

        span?.SetTag("crm.retrieval.date_filter", settings.FilterByEffectiveDate);
        span?.SetTag("crm.retrieval.chunks", chunks.Count);
        span?.SetTag("crm.retrieval.documents", string.Join(", ", documents.Select(d => d.Id)));
        return new(documents, ranked.Take(6).ToList(), settings.FilterByEffectiveDate);
    }
}
