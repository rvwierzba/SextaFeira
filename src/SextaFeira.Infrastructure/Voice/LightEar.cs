using System.Diagnostics;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;
using SherpaOnnx;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O ouvido do celular: FastConformer da NVIDIA só de português, 136 MB em vez de 670. Erra mais que o da web em nomes
/// próprios (10,4% das palavras contra 3,5% nas gravações de uso), mas usa um terço da memória e do tempo, e no celular ela é
/// dividida com o modelo e a voz. Licença CC BY-NC 4.0: só uso não comercial.
/// </summary>
public sealed class LightEar : ISpeechToText, IDisposable
{
    private const string Source = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-transducer-stt_pt_fastconformer_hybrid_large_pc-int8/resolve/8f00b3b3689a0899c9a0fb84aaf28a534e104432/";
    public static readonly IReadOnlyList<ModelFile> Files =
    [
        Part("encoder.int8.onnx", 131_201_478, "6765b0fbe07f9912b8cc6d330c6cf6a7f98473b08df4d6054c43295da9b48d69"),
        Part("decoder.int8.onnx", 3_382_423, "cbb4384f315043caec22a44e76739cd727a24ff61e0045f9cacf42e4f5e937f6"),
        Part("joiner.int8.onnx", 831_155, "51cc441a2289bf281850106ebdc2d5226caa459fde1510f6f936cc94198369b5"),
        Part("tokens.txt", 795, "c79cd022b6b04e090901e1acce380ad9476bb6a3694112199b835256bb079b9b"),
    ];
    private static ModelFile Part(string name, long size, string sha256) => new("fastconformer-pt", name, Source + name, size, sha256);
    public static string Folder => Path.Combine(DataPaths.Models, "fastconformer-pt-int8");

    // Legenda enquanto a pessoa fala: só se ouvir 4 s de som levar menos que isto. Acima, atrasaria a transcrição final.
    private const double FastEnough = 0.45;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private OfflineRecognizer? _recognizer;

    public bool IsReady => _recognizer != null;
    public bool IsFast { get; private set; }
    public string Status { get; private set; } = "carregando";
    /// <summary>Quanto leva para ouvir 4 segundos de som neste aparelho.</summary>
    public double SecondsForFour { get; private set; }

    /// <summary>Carrega o ouvido já baixado.</summary>
    public void Load()
    {
        if (_recognizer != null) return;
        var recognizer = TransducerEar.Load(Folder);
        var watch = Stopwatch.StartNew();
        TransducerEar.Decode(recognizer, new float[4 * 16000]);
        SecondsForFour = watch.Elapsed.TotalSeconds;
        IsFast = SecondsForFour < FastEnough;
        _recognizer = recognizer;
        Status = "pronto";
    }

    public async Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<byte> pcm16Mono16k, CancellationToken ct = default)
    {
        var recognizer = _recognizer ?? throw new InvalidOperationException("O ouvido ainda não carregou.");
        var samples = Pcm.ToFloat(pcm16Mono16k.Span);
        await _lock.WaitAsync(ct);
        try
        {
            var watch = Stopwatch.StartNew();
            var text = await Task.Run(() => TransducerEar.Decode(recognizer, samples), ct);
            return new TranscriptionResult(text, 0, watch.Elapsed);
        }
        finally { _lock.Release(); }
    }

    public void Dispose() => _recognizer?.Dispose();
}
