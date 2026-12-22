using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;
using SherpaOnnx;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Reconhecimento de fala padrão: NVIDIA Parakeet TDT 0.6B v3 ajustado para o português do Brasil (TAGARELA), no
/// processador, 100% local e gratuito. Comparado ao original com tests/SextaFeira.Evals --ears.
/// Se não carregar, ou se o usuário preferir, quem transcreve é o Whisper.
/// </summary>
public sealed class ParakeetSpeechToText(ISettingsStore settings, WhisperSpeechToText whisper, ILogger<ParakeetSpeechToText> logger)
    : ISpeechToText, IHostedService, IDisposable
{
    private const string Source = "https://huggingface.co/alefiury/parakeet-tdt-0.6b-v3-ptBR-TAGARELA-onnx/resolve/6235416f71c11eeaf81c534c9a78b1ebd38ecdb9/";
    private const string Folder = "parakeet-tdt-0.6b-v3-ptbr-tagarela-int8";
    private const string Encoder = "encoder-model.int8.onnx", Combined = "decoder_joint-model.int8.onnx", Vocabulary = "vocab.txt";
    private static readonly ModelFile[] Files =
    [
        new(Encoder, 654315802, "5569fdd4b0362eeb9e95078286eb16401d1963bb9e11f0a3ab61fe5fd4baf6dd"),
        new(Combined, 18309470, "f898366fa233e2e9a1471d31ae4b8423500f6d2a8471798c7a48a23d648a3e0f"),
        new(Vocabulary, 93939, "I44679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
    ];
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
                _recognizer = Load(dir);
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

    private async Task<string> EnsureModelAsync(CancellationToken ct)
    {
        var dir = Path.Combine(DataPaths.Models, Folder);
        if (File.Exists(Path.Combine(dir, "joiner.int8.onnx"))) return dir;
        await ModelPackage.EnsureFilesAsync(Source, Folder, Files, "reconhecimento de voz", s => _status = s, logger, ct);
        _status = "preparando o reconhecimento de voz...";
        await Task.Run(() => Adapt(dir), ct);
        return dir;
    }

    /// <summary>Deixa os arquivos baixados no formato do sherpa-onnx. O juntador é gravado por último: ele marca que terminou.</summary>
    internal static void Adapt(string dir)
    {
        string At(string file) => Path.Combine(dir, file);
        var (decoder, joiner) = TransducerSplit.Split(File.ReadAllBytes(At(Combined)));
        File.WriteAllBytes(At("decoder.int8.onnx"), decoder);
        File.Move(At(Vocabulary), At("tokens.txt"), overwrite: true);
        using (var encoder = new FileStream(At(Encoder), FileMode.Append)) encoder.Write(TransducerSplit.EncoderTags());
        File.Move(At(Encoder), At("encoder.int8.onnx"), overwrite: true);
        File.WriteAllBytes(At("joiner.tmp"), joiner);
        File.Move(At("joiner.tmp"), At("joiner.int8.onnx"), overwrite: true);
        File.Delete(At(Combined));
    }

    internal static OfflineRecognizer Load(string dir)
    {
        var c = new OfflineRecognizerConfig();
        c.ModelConfig.Transducer.Encoder = Path.Combine(dir, "encoder.int8.onnx");
        c.ModelConfig.Transducer.Decoder = Path.Combine(dir, "decoder.int8.onnx");
        c.ModelConfig.Transducer.Joiner = Path.Combine(dir, "joiner.int8.onnx");
        c.ModelConfig.Tokens = Path.Combine(dir, "tokens.txt");
        c.ModelConfig.ModelType = "nemo_transducer";
        c.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        var recognizer = new OfflineRecognizer(c);
        Decode(recognizer, new float[16000]); // a primeira passada é lenta; faz agora e não na primeira fala
        return recognizer;
    }

    internal static string Decode(OfflineRecognizer recognizer, float[] samples)
    {
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(16000, samples);
        recognizer.Decode(stream);
        return Clean(stream.Result.Text.Trim());
    }

    private const string Cyrillic = "абвгдезийклмнопрстуфхыэіј";
    private const string Latin = "abvgdeziiklmnoprstufhieij";

    /// <summary>O modelo conhece 25 línguas e às vezes escreve em letra russa o som que ouviu: "Но Google" era "no Google".</summary>
    internal static string Clean(string text) => InLatin(Regex.Replace(Regex.Replace(text, @"(?<=\p{L})<unk>(?=\p{L})", "-"), @"\s*<unk>", "")).Trim();

    internal static string InLatin(string text) => string.Concat(text.Select(c =>
        Cyrillic.IndexOf(char.ToLowerInvariant(c)) is >= 0 and var i ? char.IsUpper(c) ? char.ToUpperInvariant(Latin[i]) : Latin[i] : c));

    public void Dispose() => _recognizer?.Dispose();
}
