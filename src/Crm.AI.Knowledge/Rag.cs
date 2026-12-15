using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Crm.AI.Gateway;
using Crm.AI.ControlPlane;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Knowledge;

// RAG pipeline: ingest (chunk) -> embed -> filter (metadata) -> hybrid search -> fuse -> rerank.

public sealed record Chunk(string Id, PolicyDocument Document, string Text);
public sealed record RetrievedChunk(string ChunkId, string DocumentId, string Title, string Text, bool Effective,
    int KeywordScore, double VectorScore, double FusedScore, double RerankScore);
public sealed record RetrievalResult(IReadOnlyList<PolicyDocument> Documents, IReadOnlyList<RetrievedChunk> Chunks, bool DateFilter,
    string Embedder = HashingEmbedder.Label, string? Warning = null);

public sealed record EmbeddingBatch(float[][] Vectors, string Embedder, bool Semantic, string? Warning = null);

/// <summary>Embeds a batch in ONE call so the query and every chunk always live in the same vector space.</summary>
public interface IEmbedder { Task<EmbeddingBatch> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default); }

/// <summary>
/// OFFLINE STAND-IN for an embedding model: hashed character trigrams. It measures spelling overlap,
/// not meaning. Used by the Simulated provider and as the fallback when OpenAI embeddings fail.
/// </summary>
public sealed class HashingEmbedder : IEmbedder
{
    public const string Label = "hashing-trigram (offline stand-in)";

    public Task<EmbeddingBatch> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        Task.FromResult(new EmbeddingBatch(texts.Select(Embed).ToArray(), Label, Semantic: false));

    private static float[] Embed(string text)
    {
        var v = new float[256];
        foreach (var word in Text.Words(text))
            for (var i = 0; i + 3 <= word.Length; i++)
                v[(word[i] * 961 + word[i + 1] * 31 + word[i + 2]) % v.Length]++;
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        return norm == 0 ? v : v.Select(x => x / norm).ToArray();
    }
}

/// <summary>
/// Real semantic embeddings (OpenAI). Vectors are cached by text, so policy chunks are embedded once and only the
/// query costs a call afterwards. If OpenAI fails, the WHOLE batch falls back to the offline embedder (never mixed
/// vector spaces) and the warning travels with the result.
/// </summary>
public sealed class OpenAiEmbedder(OpenAiEmbeddingClient client, HashingEmbedder fallback, GatewayOptions options) : IEmbedder
{
    private readonly ConcurrentDictionary<string, float[]> _cache = new();

    public async Task<EmbeddingBatch> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        try
        {
            if (options.SimulateOutage) throw new ModelProviderException("Simulated provider outage", System.Net.HttpStatusCode.ServiceUnavailable, retryable: true);
            var missing = texts.Where(t => !_cache.ContainsKey(t)).Distinct().ToList();
            if (missing.Count > 0)
            {
                var result = await client.EmbedAsync(missing, ct);
                for (var i = 0; i < missing.Count; i++) _cache[missing[i]] = result.Vectors[i];
            }
            return new(texts.Select(t => _cache[t]).ToArray(), options.EmbeddingModel, Semantic: true);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is ModelProviderException or HttpRequestException or OperationCanceledException)
        {
            var batch = await fallback.EmbedAsync(texts, ct);
            return batch with { Warning = $"Embeddings fell back to the offline stand-in: {ex.Message}" };
        }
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
        // One batch: query first, then every chunk. Same embedder, same vector space.
        var batch = await embedder.EmbedAsync(chunks.Select(c => c.Document.Title + " " + c.Text).Prepend(query).ToList(), ct);
        var vector = batch.Vectors[0];
        var scored = chunks.Select((c, i) => new
        {
            Chunk = c,
            Keyword = Text.Words(c.Document.Title + " " + c.Text).Count(words.Contains),
            Vector = (double)batch.Vectors[i + 1].Zip(vector, (a, b) => a * b).Sum()
        }).ToList();

        // Reciprocal rank fusion of the keyword ranking and the vector ranking.
        var byKeyword = scored.OrderByDescending(x => x.Keyword).Select(x => x.Chunk.Id).ToList();
        var byVector = scored.OrderByDescending(x => x.Vector).Select(x => x.Chunk.Id).ToList();

        // Keyword hits are candidates. With REAL embeddings, a chunk that shares no words but is close in meaning is too.
        var ranked = scored.Where(x => x.Keyword > 0 || (batch.Semantic && x.Vector >= settings.SemanticMinScore)).Select(x =>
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
        span?.SetTag("crm.retrieval.embedder", batch.Embedder);
        if (batch.Warning is not null) span?.SetTag("crm.retrieval.embedder_warning", batch.Warning);
        span?.SetTag("crm.retrieval.documents", string.Join(", ", documents.Select(d => d.Id)));
        return new(documents, ranked.Take(6).ToList(), settings.FilterByEffectiveDate, batch.Embedder, batch.Warning);
    }
}
