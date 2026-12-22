using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>Sentido das frases pelo Ollama. Sem ele ou sem o modelo, devolve nulo e só tenta de novo dois minutos depois.</summary>
public sealed class LocalEmbedder(OllamaEngine ollama, ILogger<LocalEmbedder> logger) : ITextEmbedder
{
    private const int Size = 256; // o EmbeddingGemma foi treinado para poder ser encurtado: treina 3 vezes mais rápido
    private const int Batch = 64;
    private DateTime _retryAt = DateTime.MinValue;

    public async Task<IReadOnlyList<float[]>?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        if (DateTime.UtcNow < _retryAt) return null;
        try
        {
            var all = new List<float[]>();
            foreach (var part in texts.Chunk(Batch))
                all.AddRange((await ollama.EmbedAsync(part.Select(t => "task: classification | query: " + t).ToList(), ct)).Select(Shorten));
            return all.Count == texts.Count ? all : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _retryAt = DateTime.UtcNow.AddMinutes(2);
            logger.LogWarning("Aprendizado pausado: o modelo de vetores não respondeu ({Reason}).", ex.Message);
            return null;
        }
    }

    private static float[] Shorten(float[] v)
    {
        var cut = v.Take(Size).ToArray();
        var length = MathF.Sqrt(cut.Sum(x => x * x));
        return length > 0 ? cut.Select(x => x / length).ToArray() : cut;
    }
}
