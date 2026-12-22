using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;
using SherpaOnnx;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Voz brasileira gerada neste computador, igual em qualquer navegador ou celular. As vozes estão em <see cref="Voices"/>.
/// Tocar um áudio nosso (em vez da voz do navegador) também deixa o cancelamento de eco do microfone funcionar.
/// </summary>
public sealed class LocalTextToSpeech(ISettingsStore settings, ILogger<LocalTextToSpeech> logger) : ITextToSpeech, IHostedService, IDisposable
{
    public const string DeviceVoice = "navegador";
    private sealed record Voice(string Package, int Speaker);

    private static readonly Dictionary<string, Voice> Voices = new()
    {
        ["f1"] = new("tts-models/sherpa-onnx-supertonic-3-tts-int8-2026-05-11", 0), // Supertonic 3, OpenRAIL-M
        ["dora"] = new("tts-models/kokoro-multi-lang-v1_0", 42),   // Kokoro, Apache 2.0
        ["alex"] = new("tts-models/kokoro-multi-lang-v1_0", 43),
        ["dii"] = new("tts-models/vits-piper-pt_BR-dii-high", 0),  // CC BY-NC-SA: só uso pessoal
        ["faber"] = new("tts-models/vits-piper-pt_BR-faber-medium", 0), // CC0
    };

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private OfflineTts? _tts;
    private string? _loadedPackage;

    public string Status { get; private set; } = "carregando";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        settings.Changed += OnSettingsChanged;
        _ = Task.Run(PrepareAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= OnSettingsChanged;
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    private void OnSettingsChanged(AssistantSettings _) => Task.Run(PrepareAsync);

    private Voice? Current => settings.Current.Voice.Speaker == DeviceVoice ? null
        : Voices.GetValueOrDefault(settings.Current.Voice.Speaker) ?? Voices["f1"];

    private async Task PrepareAsync()
    {
        if (Current is not { } voice) { Status = "voz do navegador"; return; }
        await _lock.WaitAsync();
        try
        {
            if (_loadedPackage == voice.Package) { Status = "pronta"; return; }
            var dir = await ModelPackage.EnsureAsync(voice.Package, "voz", s => Status = s, logger, _stopping.Token);
            Status = "carregando voz...";
            var tts = new OfflineTts(BuildConfig(dir));
            _tts?.Dispose();
            (_tts, _loadedPackage) = (tts, voice.Package);
            Generate(tts, voice, "Oi, tudo bem?", 1f); // a primeira geração é lenta
            Status = "pronta";
            logger.LogInformation("Voz pronta: {Voice}.", settings.Current.Voice.Speaker);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Status = $"erro: {ex.Message}";
            logger.LogError(ex, "A voz local não carregou.");
        }
        finally { _lock.Release(); }
    }

    private static OfflineTtsGeneratedAudio Generate(OfflineTts tts, Voice voice, string text, float speed)
    {
        if (!voice.Package.Contains("supertonic")) return tts.Generate(text, speed, voice.Speaker);
        var g = new OfflineTtsGenerationConfig
        {
            Sid = voice.Speaker,
            Speed = speed * 1.05f, // o ritmo natural recomendado pelo modelo
            NumSteps = 5,          // 8 passos quase dobram o tempo
            SilenceScale = 0.2f,
            // O modelo só tem "pt" e sorteia uma variação por frase, às vezes com sotaque de Portugal.
            // A semente 2 é a variação brasileira que o usuário escolheu de ouvido.
            Extra = new System.Collections.Hashtable { ["lang"] = "pt", ["seed"] = 2 },
        };
        return tts.GenerateWithConfig(text, g, null);
    }

    private static OfflineTtsConfig BuildConfig(string dir)
    {
        var c = new OfflineTtsConfig();
        if (File.Exists(Path.Combine(dir, "vector_estimator.int8.onnx")))
        {
            c.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4); // com 6 fica mais lento
            c.Model.Supertonic.DurationPredictor = Path.Combine(dir, "duration_predictor.int8.onnx");
            c.Model.Supertonic.TextEncoder = Path.Combine(dir, "text_encoder.int8.onnx");
            c.Model.Supertonic.VectorEstimator = Path.Combine(dir, "vector_estimator.int8.onnx");
            c.Model.Supertonic.Vocoder = Path.Combine(dir, "vocoder.int8.onnx");
            c.Model.Supertonic.TtsJson = Path.Combine(dir, "tts.json");
            c.Model.Supertonic.UnicodeIndexer = Path.Combine(dir, "unicode_indexer.bin");
            c.Model.Supertonic.VoiceStyle = Path.Combine(dir, "voice.bin");
            return c;
        }
        c.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
        var tokens = Path.Combine(dir, "tokens.txt");
        var phonemes = Path.Combine(dir, "espeak-ng-data");
        if (File.Exists(Path.Combine(dir, "voices.bin")))
        {
            c.Model.Kokoro.Model = Path.Combine(dir, "model.onnx");
            c.Model.Kokoro.Voices = Path.Combine(dir, "voices.bin");
            c.Model.Kokoro.Tokens = tokens;
            c.Model.Kokoro.DataDir = phonemes;
            c.Model.Kokoro.Lang = "pt-br";
        }
        else
        {
            c.Model.Vits.Model = Directory.GetFiles(dir, "*.onnx")[0];
            c.Model.Vits.Tokens = tokens;
            c.Model.Vits.DataDir = phonemes;
        }
        return c;
    }

    public async Task<byte[]> SynthesizeAsync(string text, CancellationToken ct = default)
    {
        if (Current is not { } voice || !Regex.IsMatch(text, @"[\p{L}\p{N}]")) return [];
        // Ainda baixando ou carregando: não segura a resposta, vai só a legenda.
        if (_loadedPackage != voice.Package) return [];
        await _lock.WaitAsync(ct); // atende por ordem de chegada
        try
        {
            if (_tts is not { } tts || _loadedPackage != voice.Package) return [];
            var speed = (float)Math.Clamp(settings.Current.Voice.SpeechRate, 0.7, 1.5);
            return await Task.Run(() =>
            {
                var audio = Generate(tts, voice, text, speed);
                return Pcm.ToWav(Pcm.FromFloat(audio.Samples), audio.SampleRate);
            }, ct);
        }
        finally { _lock.Release(); }
    }

    public void Dispose() => _tts?.Dispose();
}
