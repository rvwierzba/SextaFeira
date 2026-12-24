using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;
using SherpaOnnx;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// A voz para as línguas que a Erinome não fala: Supertonic 3, feminina, no próprio aparelho. Nunca fala português.
/// Só ocupa memória depois da primeira frase em outra língua. Licença: código MIT, pesos OpenRAIL-M.
/// </summary>
/// <param name="allowed">Se a pessoa quer outras línguas neste aparelho. Desligado, fica só a legenda.</param>
public sealed class WorldVoice(IHttpClientFactory http, ILogger<WorldVoice> logger, Func<bool> allowed) : IDisposable
{
    private const string Source = "https://huggingface.co/csukuangfj2/sherpa-onnx-supertonic-3-tts-int8-2026-05-11/resolve/cca5a0e6c96e1d2c720986bf7e75fcc81dee3ae4/";
    public static readonly IReadOnlyList<ModelFile> Files =
    [
        Part("duration_predictor.int8.onnx", 3_700_147, "c3eb91414d5ff8a7a239b7fe9e34e7e2bf8a8140d8375ffb14718b1c639325db"),
        Part("text_encoder.int8.onnx", 36_416_150, "c7befd5ea8c3119769e8a6c1486c4edc6a3bc8365c67621c881bbb774b9902ff"),
        Part("vector_estimator.int8.onnx", 78_400_833, "20cd86fa5c6effedfda0e7cffe5b0569ca401c440a0c3a1d72bf39286c0db3fd"),
        Part("vocoder.int8.onnx", 25_991_073, "e923d60f53f95eb1ce235f1dc33ec56d9c057823c96fa6f8acf98f32b0da6152"),
        Part("unicode_indexer.bin", 262_144, "8402ca48e5189a8950138580b0fff64db6f072f24ac07cd54ba8b2fbb9883b30"),
        Part("voice.bin", 517_168, "67d5209b0ee8ce6c74105ffbe12fe6a7628aea3b4ba2fcb308a4a67938a93ce8"),
        Part("tts.json", 8_253, "42078d3aef1cd43ab43021f3c54f47d2d75ceb4e75f627f118890128b06a0d09"),
    ];
    private static ModelFile Part(string name, long size, string sha256) => new("supertonic-3", name, Source + name, size, sha256);
    public static string Folder => Path.Combine(DataPaths.Models, "supertonic-3-int8");
    public static long Size => Files.Sum(f => f.Size);
    public static long Downloaded => Files.Sum(f => ModelDownloader.Downloaded(f, Folder));

    private const int Speaker = 1, Steps = 5; // com 8 passos leva 60% mais tempo e a transcrição saiu igual
    private const float Pace = 1.05f;
    private const int PieceSamples = 44100 / 2;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private OfflineTts? _tts;

    public ChannelReader<byte[]> Speak(string text, string language, CancellationToken ct)
    {
        var output = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true, SingleWriter = true });
        if (!allowed() || !ModelDownloader.AllReady(Files, Folder)) { output.Writer.TryComplete(); return output.Reader; } // sem voz fica a legenda: esperar o download calaria a conversa
        _ = Task.Run(async () =>
        {
            try
            {
                await _lock.WaitAsync(ct);
                try
                {
                    var tts = _tts ??= Load();
                    var audio = tts.GenerateWithConfig(text, new OfflineTtsGenerationConfig { Sid = Speaker, Speed = Pace, NumSteps = Steps, Extra = new() { ["lang"] = language } }, (_, _, _, _) => ct.IsCancellationRequested ? 0 : 1);
                    ct.ThrowIfCancellationRequested();
                    foreach (var piece in audio.Samples.Chunk(PieceSamples)) output.Writer.TryWrite(Pcm.ToWav([.. Pcm.FromFloat(piece)], audio.SampleRate));
                    audio.Dispose();
                }
                finally { _lock.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { logger.LogError(ex, "Falha ao falar em {Language}.", language); }
            finally { output.Writer.TryComplete(); }
        }, CancellationToken.None);
        return output.Reader;
    }

    public Task DownloadAsync(IProgress<long>? progress, CancellationToken ct) => new ModelDownloader(http).EnsureAllAsync(Files, Folder, progress, ct);

    private static OfflineTts Load()
    {
        string At(string file) => Path.Combine(Folder, file);
        var c = new OfflineTtsConfig();
        c.Model.Supertonic.DurationPredictor = At("duration_predictor.int8.onnx");
        c.Model.Supertonic.TextEncoder = At("text_encoder.int8.onnx");
        c.Model.Supertonic.VectorEstimator = At("vector_estimator.int8.onnx");
        c.Model.Supertonic.Vocoder = At("vocoder.int8.onnx");
        c.Model.Supertonic.TtsJson = At("tts.json");
        c.Model.Supertonic.UnicodeIndexer = At("unicode_indexer.bin");
        c.Model.Supertonic.VoiceStyle = At("voice.bin");
        c.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        return new OfflineTts(c);
    }

    public void Dispose() => _tts?.Dispose();
}
