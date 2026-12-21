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
        : Voices.GetValueOrDefault(settings.Current.Voice.Speaker) ?? Voices["dii"];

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
            tts.Generate("Oi, tudo bem?", 1f, voice.Speaker); // a primeira geração é lenta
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

    private static OfflineTtsConfig BuildConfig(string dir)
    {
        var c = new OfflineTtsConfig();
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
        if (_loadedPackage == null) return [];
        await _lock.WaitAsync(ct); // atende por ordem de chegada
        try
        {
            if (_tts is not { } tts || _loadedPackage != voice.Package) return [];
            var speed = (float)Math.Clamp(settings.Current.Voice.SpeechRate, 0.7, 1.5);
            return await Task.Run(() =>
            {
                var audio = tts.Generate(text, speed, voice.Speaker);
                return Pcm.ToWav(Pcm.FromFloat(audio.Samples), audio.SampleRate);
            }, ct);
        }
        finally { _lock.Release(); }
    }

    public void Dispose() => _tts?.Dispose();
}
