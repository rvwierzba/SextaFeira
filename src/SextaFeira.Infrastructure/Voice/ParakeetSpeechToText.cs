using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;
using SherpaOnnx;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Reconhecimento de fala padrão: NVIDIA Parakeet TDT 0.6B v3 no processador, 100% local e gratuito.
/// Em 30 falas reais de brasileiros (FLEURS) errou 4,7% das palavras, contra 7,9% do Whisper small, em 1/6 do tempo.
/// Se não carregar, ou se o usuário preferir, quem transcreve é o Whisper.
/// </summary>
public sealed class ParakeetSpeechToText(ISettingsStore settings, WhisperSpeechToText whisper, ILogger<ParakeetSpeechToText> logger)
    : ISpeechToText, IHostedService, IDisposable
{
    private const string Package = "asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8";
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private OfflineRecognizer? _recognizer;
    private string _status = "carregando";
    private bool _failed;

    private bool UseWhisper => _failed || settings.Current.Voice.Recognizer == "whisper";
    public bool IsReady => UseWhisper ? whisper.IsReady : _recognizer != null;
    public bool IsFast => !UseWhisper;
    public string Status => UseWhisper ? $"Whisper: {whisper.Status}" : _status;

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

    private async Task PrepareAsync()
    {
        if (!UseWhisper)
        {
            await _lock.WaitAsync();
            try
            {
                if (_recognizer != null) return;
                var dir = await ModelPackage.EnsureAsync(Package, "reconhecimento de voz", s => _status = s, logger, _stopping.Token);
                _status = "carregando modelo...";
                var c = new OfflineRecognizerConfig();
                c.ModelConfig.Transducer.Encoder = Path.Combine(dir, "encoder.int8.onnx");
                c.ModelConfig.Transducer.Decoder = Path.Combine(dir, "decoder.int8.onnx");
                c.ModelConfig.Transducer.Joiner = Path.Combine(dir, "joiner.int8.onnx");
                c.ModelConfig.Tokens = Path.Combine(dir, "tokens.txt");
                c.ModelConfig.ModelType = "nemo_transducer";
                c.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
                var recognizer = new OfflineRecognizer(c);
                Decode(recognizer, new float[16000]); // a primeira passada é lenta; faz agora e não na primeira fala
                _recognizer = recognizer;
                _status = "pronto (Parakeet, neste computador)";
                logger.LogInformation("Reconhecimento de voz pronto: Parakeet.");
                return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _failed = true;
                logger.LogError(ex, "Parakeet não carregou; usando o Whisper.");
            }
            finally { _lock.Release(); }
        }
        await whisper.PrepareAsync();
    }

    public async Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<byte> pcm16Mono16k, CancellationToken ct = default)
    {
        if (UseWhisper || _recognizer is not { } recognizer) return await whisper.TranscribeAsync(pcm16Mono16k, ct);
        var samples = Pcm.ToFloat(pcm16Mono16k.Span);
        await _lock.WaitAsync(ct);
        try
        {
            var sw = Stopwatch.StartNew();
            var text = await Task.Run(() => Decode(recognizer, samples), ct);
            return new TranscriptionResult(text, 0, sw.Elapsed);
        }
        finally { _lock.Release(); }
    }

    private static string Decode(OfflineRecognizer recognizer, float[] samples)
    {
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(16000, samples);
        recognizer.Decode(stream);
        return InLatin(stream.Result.Text.Trim());
    }

    private const string Cyrillic = "абвгдезийклмнопрстуфхыэіј";
    private const string Latin = "abvgdeziiklmnoprstufhieij";

    /// <summary>O modelo conhece 25 línguas e às vezes escreve em letra russa o som que ouviu: "Но Google" era "no Google".</summary>
    internal static string InLatin(string text) => string.Concat(text.Select(c =>
        Cyrillic.IndexOf(char.ToLowerInvariant(c)) is >= 0 and var i ? char.IsUpper(c) ? char.ToUpperInvariant(Latin[i]) : Latin[i] : c));

    public void Dispose() => _recognizer?.Dispose();
}
