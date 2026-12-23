using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Reconhecimento de fala padrão: NVIDIA Parakeet TDT 0.6B v3 ajustado para o português do Brasil (TAGARELA), no
/// processador, 100% local e gratuito. Comparado ao original com tests/SextaFeira.Evals --ears.
/// Se não carregar, ou se o usuário preferir, quem transcreve é o Whisper.
/// </summary>
public sealed class ParakeetSpeechToText(IHttpClientFactory http, ISettingsStore settings, WhisperSpeechToText whisper, ILogger<ParakeetSpeechToText> logger)
    : ISpeechToText, IHostedService, IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private Parakeet? _recognizer;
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
                var dir = await EnsureModelAsync(_stopping.Token);
                _status = "carregando modelo...";
                _recognizer = new Parakeet(dir);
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
            var text = await Task.Run(() => recognizer.Listen(samples, ct), ct);
            return new TranscriptionResult(text, 0, sw.Elapsed);
        }
        finally { _lock.Release(); }
    }

    private async Task<string> EnsureModelAsync(CancellationToken ct)
    {
        var dir = Parakeet.Folder;
        if (Parakeet.IsPrepared(dir)) return dir;
        logger.LogInformation("Baixando o reconhecimento de voz.");
        await new ModelDownloader(http).EnsureAllAsync(Parakeet.Files, dir, new Percent("reconhecimento de voz", Parakeet.Files.Sum(f => f.Size), s => _status = s), ct);
        _status = "preparando o reconhecimento de voz...";
        await Task.Run(() => Parakeet.Prepare(dir), ct);
        return dir;
    }

    public void Dispose() => _recognizer?.Dispose();
}
