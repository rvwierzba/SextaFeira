using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>
/// Sentido das frases pelo EmbeddingGemma: no computador, pelo Ollama; no celular, por um llama-server próprio. Sem ele,
/// devolve nulo e só tenta de novo dois minutos depois.
/// </summary>
public sealed class LocalEmbedder(Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<float[]>>> embed, ILogger<LocalEmbedder> logger, VectorCache? cache = null) : ITextEmbedder
{
    private const int Size = 256; // o EmbeddingGemma foi treinado para poder ser encurtado: treina 3 vezes mais rápido
    private const int Batch = 64;
    private DateTime _retryAt = DateTime.MinValue;

    public LocalEmbedder(OllamaEngine ollama, ILogger<LocalEmbedder> logger, VectorCache? cache = null) : this(ollama.EmbedAsync, logger, cache) { }

    /// <summary>O motor acabou de ligar: não espera os dois minutos.</summary>
    public void Retry() => _retryAt = DateTime.MinValue;

    public async Task<IReadOnlyList<float[]>?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        var all = texts.Select(t => cache?.Find(t)).ToArray();
        var missing = Enumerable.Range(0, all.Length).Where(i => all[i] == null).ToList();
        if (missing.Count == 0) return all!;
        if (DateTime.UtcNow < _retryAt) return null;
        try
        {
            foreach (var part in missing.Chunk(Batch))
            {
                var vectors = await embed(part.Select(i => "task: classification | query: " + texts[i]).ToList(), ct);
                if (vectors.Count != part.Length) return null;
                for (var n = 0; n < part.Length; n++) all[part[n]] = Shorten(vectors[n]);
            }
            // Listas são os exemplos do aprendizado, sempre os mesmos. Uma fala sozinha não volta igual: não vale gravar.
            if (missing.Count > 1) cache?.Keep(missing.Select(i => (texts[i], all[i]!)));
            return all!;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _retryAt = DateTime.UtcNow.AddMinutes(2);
            logger.LogWarning("Aprendizado pausado: o modelo de vetores não respondeu ({Reason}).", ex.Message);
            return null;
        }
    }

    /// <summary>Vetores por um llama-server ligado com <see cref="ServerRole.Vectors"/>.</summary>
    public static async Task<IReadOnlyList<float[]>> FromServerAsync(IHttpClientFactory http, LlamaServerProcess server, IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (server.ProcessId == null) throw new InvalidOperationException("o motor de vetores não está ligado");
        using var client = http.CreateClient("llm");
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{server.BaseUrl}/v1/embeddings") { Content = JsonContent.Create(new { input = texts }) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.ApiKey);
        using var response = await client.SendAsync(message, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return json.GetProperty("data").EnumerateArray().OrderBy(d => d.GetProperty("index").GetInt32())
            .Select(d => d.GetProperty("embedding").EnumerateArray().Select(v => v.GetSingle()).ToArray()).ToList();
    }

    private static float[] Shorten(float[] v)
    {
        var cut = v.Take(Size).ToArray();
        var length = MathF.Sqrt(cut.Sum(x => x * x));
        return length > 0 ? cut.Select(x => x / length).ToArray() : cut;
    }
}
