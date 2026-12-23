using SherpaOnnx;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>Reconhecedor NeMo no formato do sherpa-onnx: é o caminho do ouvido leve.</summary>
internal static class TransducerEar
{
    internal static OfflineRecognizer Load(string dir, int? threads = null)
    {
        var c = new OfflineRecognizerConfig();
        c.ModelConfig.Transducer.Encoder = Path.Combine(dir, "encoder.int8.onnx");
        c.ModelConfig.Transducer.Decoder = Path.Combine(dir, "decoder.int8.onnx");
        c.ModelConfig.Transducer.Joiner = Path.Combine(dir, "joiner.int8.onnx");
        c.ModelConfig.Tokens = Path.Combine(dir, "tokens.txt");
        c.ModelConfig.ModelType = "nemo_transducer";
        c.ModelConfig.NumThreads = threads ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        var recognizer = new OfflineRecognizer(c);
        Decode(recognizer, new float[16000]); // a primeira passada é lenta; faz agora e não na primeira fala
        return recognizer;
    }

    internal static string Decode(OfflineRecognizer recognizer, float[] samples)
    {
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(16000, samples);
        recognizer.Decode(stream);
        return Parakeet.Clean(stream.Result.Text.Trim());
    }
}
