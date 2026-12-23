using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>Um modelo que o aparelho baixa. O endereço aponta para uma revisão fixa, e o SHA-256 confere o conteúdo.</summary>
public sealed record ModelFile(string Name, string FileName, string Url, long Size, string Sha256)
{
    /// <summary>Licença LFM Open 1.0 (Liquid AI): uso comercial só para quem fatura menos de 10 milhões de dólares por ano.</summary>
    public static readonly ModelFile Lfm3Brazilian = new("lfm3-br:q4", "lfm3-1.7b-br-q4_k_m.gguf",
        "https://huggingface.co/bartowski/fabriciocarraro_LFM3-1.7B-BR-GGUF/resolve/e2a494a9adc4e91c90327f7004e8946dc8e0ed2c/fabriciocarraro_LFM3-1.7B-BR-Q4_K_M.gguf",
        1115637248, "2e86af586d6b5a93eb243bcab697db062d586084c08d9cff2181eeef51b5f9a6");

    /// <summary>Vetores de frases, para o aprendizado. Licença Gemma: https://ai.google.dev/gemma/terms.</summary>
    public static readonly ModelFile EmbeddingGemma = new("embeddinggemma:q4", "embeddinggemma-300M-qat-Q4_0.gguf",
        "https://huggingface.co/ggml-org/embeddinggemma-300M-qat-q4_0-GGUF/resolve/8dd0ca2a66a8f14470acb0e2a71f801afbc5fb73/embeddinggemma-300M-qat-Q4_0.gguf",
        277852192, "50d28e22432a148f6f8a86eab3700f92add5d1f54baf7790675a2a4dadbccf26");
}

/// <summary>Baixa um modelo grande numa internet de celular: continua de onde parou e só entrega o arquivo conferido.</summary>
public sealed class ModelDownloader(IHttpClientFactory http)
{
    private const int MaxFailuresInARow = 6;
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);
    internal TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(30); // sem nenhum byte novo: a conexão morreu

    public static string PathOf(ModelFile model, string folder) => Path.Combine(folder, model.FileName);

    /// <summary>O arquivo só ganha o nome final depois de conferido, então nome e tamanho bastam.</summary>
    public static bool IsReady(ModelFile model, string folder) => new FileInfo(PathOf(model, folder)) is { Exists: true } f && f.Length == model.Size;

    public static long Downloaded(ModelFile model, string folder) =>
        IsReady(model, folder) ? model.Size : new FileInfo(PathOf(model, folder) + ".part") is { Exists: true } f ? f.Length : 0;

    public static bool AllReady(IEnumerable<ModelFile> files, string folder) => files.All(f => IsReady(f, folder));

    /// <summary>Um modelo em vários arquivos; o progresso é a soma de todos.</summary>
    public async Task EnsureAllAsync(IReadOnlyList<ModelFile> files, string folder, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var before = 0L;
        foreach (var file in files)
        {
            var done = before;
            await EnsureAsync(file, folder, new Offset(progress, done), ct);
            before += file.Size;
        }
        progress?.Report(before);
    }

    private sealed class Offset(IProgress<long>? to, long from) : IProgress<long> { public void Report(long value) => to?.Report(from + value); }

    public async Task<string> EnsureAsync(ModelFile model, string folder, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var path = PathOf(model, folder);
        if (IsReady(model, folder)) return path;
        Directory.CreateDirectory(folder);
        var part = path + ".part";

        for (var failures = 0; Downloaded(model, folder) < model.Size;)
        {
            var before = Downloaded(model, folder);
            try { await ContinueAsync(model, part, progress, ct); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested && !IsDiskFull(ex))
            {
                failures = Downloaded(model, folder) > before ? 1 : failures + 1;
                if (failures >= MaxFailuresInARow) throw new IOException("A internet caiu várias vezes. O que já baixou está guardado: tente de novo.", ex);
                await Task.Delay(RetryDelay, ct);
            }
        }

        await using (var file = File.OpenRead(part))
        {
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
            if (file.Length != model.Size || hash != model.Sha256)
            {
                file.Close();
                File.Delete(part);
                throw new InvalidDataException("O modelo baixado veio diferente do original e foi apagado. Baixe de novo.");
            }
        }
        File.Move(part, path, overwrite: true);
        return path;
    }

    private async Task ContinueAsync(ModelFile model, string part, IProgress<long>? progress, CancellationToken ct)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
        silence.CancelAfter(Silence);
        var have = new FileInfo(part) is { Exists: true } f ? f.Length : 0;
        using var client = http.CreateClient("llm"); // sem limite de tempo
        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, silence.Token);
        response.EnsureSuccessStatusCode();
        // Servidor que ignora o pedido de continuar manda tudo de novo: recomeça do zero em vez de colar errado.
        if (have > 0 && (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != have)) have = 0;

        await using var from = await response.Content.ReadAsStreamAsync(silence.Token);
        await using var to = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read);
        var buffer = new byte[256 * 1024];
        var reported = have;
        progress?.Report(have);
        int read;
        while ((read = await from.ReadAsync(buffer, silence.Token)) > 0)
        {
            silence.CancelAfter(Silence);
            have += read;
            if (have > model.Size) throw new InvalidDataException("O arquivo é maior do que o modelo esperado.");
            await to.WriteAsync(buffer.AsMemory(0, read), ct);
            if (have - reported >= 2_000_000 || have == model.Size) progress?.Report(reported = have);
        }
        if (have < model.Size) throw new IOException("A conexão fechou antes do fim.");
    }

    private static bool IsDiskFull(Exception ex) => (ex.HResult & 0xFFFF) is 0x70 or 0x27 or 28; // Windows; ENOSPC
}
