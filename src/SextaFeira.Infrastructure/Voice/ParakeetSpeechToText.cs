using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Reconhecimento de fala padrão: NVIDIA Parakeet TDT 0.6B v3 ajustado para o português do Brasil (TAGARELA), no
/// processador, 100% local e gratuito. Comparado ao original com tests/SextaFeira.Evals --ears.
/// Se não carregar, quem transcreve é o Whisper. Não é uma escolha da pessoa: nas gravações dela, ele erra mais e demora sete vezes mais.
/// </summary>
public sealed class ParakeetSpeechToText(IHttpClientFactory http, ISettingsStore settings, WhisperSpeechToText whisper, WorldVoice voice, ILogger<ParakeetSpeechToText> logger)
    : ISpeechToText, IHostedService, IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private Parakeet? _recognizer, _world;
    private string _language = SpokenLanguage.Portuguese;
    private string _status = "carregando";
    private bool _failed;

    private bool UseWhisper => _failed;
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
                if (_recognizer != null) { _ = Task.Run(FollowLanguagesAsync); return; }
                var dir = await EnsureModelAsync(_stopping.Token);
                _status = "carregando modelo...";
                _recognizer = new Parakeet(dir);
                _status = "pronto (Parakeet, neste computador)";
                logger.LogInformation("Reconhecimento de voz pronto: Parakeet.");
                _ = Task.Run(FollowLanguagesAsync);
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
            var brazilian = Task.Run(() => recognizer.Listen(samples, ct), ct);
            if (_world is not { } world) return new TranscriptionResult(await brazilian, 0, sw.Elapsed);
            // Os dois juntos: um depois do outro dobraria a espera.
            var original = Task.Run(() => world.Listen(samples, ct), ct);
            await Task.WhenAll(brazilian, original);
            (var text, _language) = WorldEar.Choose(brazilian.Result, original.Result, _language);
            return new TranscriptionResult(text, 0, sw.Elapsed);
        }
        finally { _lock.Release(); }
    }

    private readonly SemaphoreSlim _worldLock = new(1, 1);

    /// <summary>Liga ou desliga o ouvido das outras línguas. O português não espera por ele.</summary>
    private async Task FollowLanguagesAsync()
    {
        await _worldLock.WaitAsync();
        try
        {
            var wanted = settings.Current.Voice.OtherLanguages ?? true;
            if (wanted == (_world != null)) return;
            Parakeet? next = null;
            if (wanted)
            {
                _status = "pronto; baixando as outras línguas";
                if (!Parakeet.IsPrepared(WorldEar.Folder)) await new ModelDownloader(http).EnsureAllAsync(WorldEar.Files, WorldEar.Folder, new Percent("outras línguas", WorldEar.Size, s => _status = $"pronto; {s}"), _stopping.Token);
                Parakeet.Prepare(WorldEar.Folder);
                await voice.DownloadAsync(null, _stopping.Token);
                next = new Parakeet(WorldEar.Folder);
            }
            await _lock.WaitAsync();
            Parakeet? old;
            try { (old, _world, _language) = (_world, next, SpokenLanguage.Portuguese); } finally { _lock.Release(); }
            old?.Dispose();
            _status = next != null ? "pronto (Parakeet, neste computador, em várias línguas)" : "pronto (Parakeet, neste computador)";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status = "pronto (só português: as outras línguas não carregaram)"; logger.LogError(ex, "O ouvido das outras línguas não carregou."); }
        finally { _worldLock.Release(); }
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

    public void Dispose() { _recognizer?.Dispose(); _world?.Dispose(); }
}
