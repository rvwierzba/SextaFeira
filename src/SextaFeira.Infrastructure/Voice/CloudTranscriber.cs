using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Segunda transcrição, mais precisa, com o Whisper large-v3-turbo da Groq (plano gratuito).
/// Só recebe falas que o Whisper local já reconheceu como dirigidas à assistente. Se falhar, vale a local.
/// </summary>
public sealed class CloudTranscriber(IHttpClientFactory http, ISettingsStore settings, ILogger<CloudTranscriber> logger)
{
    private DateTime _retryAt = DateTime.MinValue;

    private string? ApiKey => settings.Current.Groq.ApiKey is { Length: > 0 } k ? k : Environment.GetEnvironmentVariable("GROQ_API_KEY");

    public bool Enabled => settings.Current.Voice.CloudTranscription && !string.IsNullOrWhiteSpace(ApiKey) && DateTime.UtcNow >= _retryAt;

    public async Task<string?> TranscribeAsync(byte[] pcm16Mono16k, CancellationToken ct = default)
    {
        if (!Enabled) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(ToWav(pcm16Mono16k));
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(file, "file", "fala.wav");
            form.Add(new StringContent("whisper-large-v3-turbo"), "model");
            form.Add(new StringContent("pt"), "language");
            form.Add(new StringContent("Sexta-Feira, assistente pessoal."), "prompt");
            form.Add(new StringContent("0"), "temperature");
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.Current.Groq.BaseUrl.TrimEnd('/')}/audio/transcriptions") { Content = form };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            using var client = http.CreateClient("llm");
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return doc.RootElement.GetProperty("text").GetString()?.Trim();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _retryAt = DateTime.UtcNow.AddMinutes(2);
            logger.LogWarning("Transcrição na nuvem falhou ({Error}); usando só a local por 2 minutos.", ex.Message);
            return null;
        }
    }

    public static byte[] ToWav(byte[] pcm)
    {
        using var ms = new MemoryStream(44 + pcm.Length);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
        return ms.ToArray();
    }
}
