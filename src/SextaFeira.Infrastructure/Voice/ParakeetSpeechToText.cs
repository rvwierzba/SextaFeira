using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;
using SherpaOnnx;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Reconhecimento de fala padrão: NVIDIA Parakeet TDT 0.6B v3 ajustado para o português do Brasil (TAGARELA), no
/// processador, 100% local e gratuito. Comparado ao original com tests/SextaFeira.Evals --ears.
/// Se não carregar, ou se o usuário preferir, quem transcreve é o Whisper.
/// </summary>
public sealed class ParakeetSpeechToText(IHttpClientFactory http, ISettingsStore settings, WhisperSpeechToText whisper, ILogger<ParakeetSpeechToText> logger)
    : ISpeechToText, IHostedService, IDisposable
{
    private const string Source = "https://huggingface.co/alefiury/parakeet-tdt-0.6b-v3-ptBR-TAGARELA-onnx/resolve/6235416f71c11eeaf81c534c9a78b1ebd38ecdb9/";
    private const string Folder = "parakeet-tdt-0.6b-v3-ptbr-tagarela-int8";
    private const string Encoder = "encoder-model.int8.onnx", Combined = "decoder_joint-model.int8.onnx", Vocabulary = "vocab.txt";
    internal static readonly IReadOnlyList<ModelFile> Files =
    [
        File(Encoder, 654315802, "5569fdd4b0362eeb9e95078286eb16401d1963bb9e11f0a3ab61fe5fd4baf6dd"),
        File(Combined, 18309470, "f898366fa233e2e9a1471d31ae4b8423500f6d2a8471798c7a48a23d648a3e0f"),
        File(Vocabulary, 93939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
    ];
    private static ModelFile File(string name, long size, string sha256) => new("parakeet-br", name, Source + name, size, sha256);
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
                var dir = await EnsureModelAsync(_stopping.Token);
                _status = "carregando modelo...";
                _recognizer = TransducerEar.Load(dir);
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
            var text = await Task.Run(() => TransducerEar.Decode(recognizer, samples), ct);
            return new TranscriptionResult(text, 0, sw.Elapsed);
        }
        finally { _lock.Release(); }
    }

    private async Task<string> EnsureModelAsync(CancellationToken ct)
    {
        var dir = Path.Combine(DataPaths.Models, Folder);
        if (System.IO.File.Exists(Path.Combine(dir, "joiner.int8.onnx"))) return dir;
        logger.LogInformation("Baixando o reconhecimento de voz.");
        await new ModelDownloader(http).EnsureAllAsync(Files, dir, new Percent("reconhecimento de voz", Files.Sum(f => f.Size), s => _status = s), ct);
        _status = "preparando o reconhecimento de voz...";
        await Task.Run(() => Adapt(dir), ct);
        return dir;
    }

    /// <summary>Deixa os arquivos baixados no formato do sherpa-onnx. O juntador é gravado por último: ele marca que terminou.</summary>
    internal static void Adapt(string dir)
    {
        string At(string file) => Path.Combine(dir, file);
        var (decoder, joiner) = TransducerSplit.Split(System.IO.File.ReadAllBytes(At(Combined)));
        System.IO.File.WriteAllBytes(At("decoder.int8.onnx"), decoder);
        System.IO.File.Move(At(Vocabulary), At("tokens.txt"), overwrite: true);
        using (var encoder = new FileStream(At(Encoder), FileMode.Append)) encoder.Write(TransducerSplit.EncoderTags());
        System.IO.File.Move(At(Encoder), At("encoder.int8.onnx"), overwrite: true);
        System.IO.File.WriteAllBytes(At("joiner.tmp"), joiner);
        System.IO.File.Move(At("joiner.tmp"), At("joiner.int8.onnx"), overwrite: true);
        System.IO.File.Delete(At(Combined));
    }

    public void Dispose() => _recognizer?.Dispose();
}
