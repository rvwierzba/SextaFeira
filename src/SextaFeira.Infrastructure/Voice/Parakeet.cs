using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O ouvido, o mesmo na web e no celular: NVIDIA Parakeet TDT 0.6B v3 ajustado para o português do Brasil (TAGARELA).
/// Roda direto no ONNX Runtime. No celular, com os pesos lidos do arquivo (<see cref="MappedModel"/>): pelo sherpa-onnx,
/// o mesmo modelo prendia 1,2 GB de memória e não cabia.
/// </summary>
internal sealed class Parakeet : IDisposable
{
    private const string Source = "https://huggingface.co/alefiury/parakeet-tdt-0.6b-v3-ptBR-TAGARELA-onnx/resolve/6235416f71c11eeaf81c534c9a78b1ebd38ecdb9/";
    private const string Encoder = "encoder-model.int8.onnx", Combined = "decoder_joint-model.int8.onnx", Vocabulary = "vocab.txt";
    public static readonly IReadOnlyList<ModelFile> Files =
    [
        Part(Encoder, 654315802, "5569fdd4b0362eeb9e95078286eb16401d1963bb9e11f0a3ab61fe5fd4baf6dd"),
        Part(Combined, 18309470, "f898366fa233e2e9a1471d31ae4b8423500f6d2a8471798c7a48a23d648a3e0f"),
        Part(Vocabulary, 93939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
    ];
    private static ModelFile Part(string name, long size, string sha256) => new("parakeet-br", name, Source + name, size, sha256);

    public static string Folder => Path.Combine(DataPaths.Models, "parakeet-tdt-0.6b-v3-ptbr-tagarela-int8");
    public static long Size => Files.Sum(f => f.Size);
    /// <summary>Quanto já baixou; preparado, os arquivos têm outros nomes.</summary>
    public static long Downloaded => IsPrepared(Folder) ? Size : Files.Sum(f => ModelDownloader.Downloaded(f, Folder));

    /// <summary>Baixado e já preparado.</summary>
    public static bool IsPrepared(string dir) => File.Exists(Path.Combine(dir, "joiner.int8.onnx"));

    /// <summary>Separa o decodificador do juntador: assim o primeiro só roda quando sai uma palavra nova. O juntador é gravado por último e marca que terminou.</summary>
    public static void Prepare(string dir)
    {
        if (IsPrepared(dir)) return;
        string At(string file) => Path.Combine(dir, file);
        var (decoder, joiner) = TransducerSplit.Split(File.ReadAllBytes(At(Combined)));
        File.WriteAllBytes(At("decoder.int8.onnx"), decoder);
        File.WriteAllBytes(At("joiner.tmp"), joiner);
        // Os originais só mudam de nome no fim: fechar o aplicativo no meio não pode custar outro download.
        File.Copy(At(Vocabulary), At("tokens.txt"), overwrite: true);
        File.Move(At(Encoder), At("encoder.int8.onnx"), overwrite: true);
        File.Move(At("joiner.tmp"), At("joiner.int8.onnx"), overwrite: true);
        File.Delete(At(Combined));
        File.Delete(At(Vocabulary));
    }

    private const int Encoded = 1024, Hidden = 640, MaxPerFrame = 10;
    private readonly InferenceSession _encoder, _decoder, _joiner;
    private readonly string[] _words;
    private readonly int _blank;

    /// <param name="lean">Celular: um terço da memória, um pouco mais lento.</param>
    public Parakeet(string dir, bool lean = false, int? threads = null)
    {
        _words = [.. File.ReadAllLines(Path.Combine(dir, "tokens.txt")).Select(l => l[..l.LastIndexOf(' ')])];
        _blank = _words.Length - 1;
        InferenceSession Open(string file, int n)
        {
            using var options = new SessionOptions { IntraOpNumThreads = n, EnableCpuMemArena = !lean, EnableMemoryPattern = !lean };
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            if (lean) options.AddSessionConfigEntry("session.disable_prepacking", "1"); // é outra cópia dos pesos, arrumada para ir mais rápido
            var path = Path.Combine(dir, file);
            return new InferenceSession(lean ? MappedModel.For(path) : path, options);
        }
        _encoder = Open("encoder.int8.onnx", threads ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
        (_decoder, _joiner) = (Open("decoder.int8.onnx", 1), Open("joiner.int8.onnx", 1));
        Listen(new float[16000]); // a primeira passada é lenta; faz agora e não na primeira fala
    }

    /// <param name="ct">Larga no meio: a legenda provisória dá a vez à fala completa.</param>
    public string Listen(float[] samples, CancellationToken ct = default)
    {
        using var run = new RunOptions();
        using var stop = ct.Register(() => run.Terminate = true);
        try { return Clean(Decode(samples, run, ct)); }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
    }

    private string Decode(float[] samples, RunOptions run, CancellationToken ct)
    {
        var mel = MelSpectrogram.Compute(samples, out var frames);
        using var signal = OrtValue.CreateTensorValueFromMemory(mel, [1, MelSpectrogram.Bands, frames]);
        using var length = OrtValue.CreateTensorValueFromMemory(new long[] { frames }, [1]);
        using var heard = _encoder.Run(run, ["audio_signal", "length"], [signal, length], ["outputs", "encoded_lengths"]);
        var steps = (int)heard[1].GetTensorDataAsSpan<long>()[0];
        var stride = (int)heard[0].GetTensorTypeAndShape().Shape[2];

        var text = new System.Text.StringBuilder();
        var frame = new float[Encoded];
        using var one = OrtValue.CreateTensorValueFromMemory(new[] { 1 }, [1]);
        using var frameInput = OrtValue.CreateTensorValueFromMemory(frame, [1, Encoded, 1]);
        var token = _blank;
        var states = new[] { OrtValue.CreateTensorValueFromMemory(new float[2 * Hidden], [2, 1, Hidden]), OrtValue.CreateTensorValueFromMemory(new float[2 * Hidden], [2, 1, Hidden]) };
        OrtValue? predicted = null;
        try
        {
            for (int t = 0, here = 0; t < steps;)
            {
                ct.ThrowIfCancellationRequested();
                if (predicted == null)
                {
                    using var last = OrtValue.CreateTensorValueFromMemory(new[] { token }, [1, 1]);
                    var next = _decoder.Run(run, ["targets", "target_length", "input_states_1", "input_states_2"], [last, one, states[0], states[1]], ["decoder_outputs", "output_states_1", "output_states_2"]);
                    foreach (var s in states) s.Dispose();
                    (predicted, states[0], states[1]) = (next[0], next[1], next[2]);
                }
                var all = heard[0].GetTensorDataAsSpan<float>();
                for (var i = 0; i < Encoded; i++) frame[i] = all[i * stride + t];
                using var scores = _joiner.Run(run, ["encoder_outputs", "decoder_outputs"], [frameInput, predicted], ["outputs"]);
                var s2 = scores[0].GetTensorDataAsSpan<float>();
                var best = Largest(s2[..(_blank + 1)]);
                var advance = Largest(s2[(_blank + 1)..]);
                if (best != _blank)
                {
                    text.Append(_words[token = best]);
                    predicted.Dispose();
                    predicted = null;
                    here++;
                }
                if (advance > 0) (t, here) = (t + advance, 0);
                else if (best == _blank || here >= MaxPerFrame) (t, here) = (t + 1, 0);
            }
        }
        finally { predicted?.Dispose(); foreach (var s in states) s.Dispose(); }
        return text.ToString().Replace('▁', ' ').Trim();
    }

    private static int Largest(ReadOnlySpan<float> values)
    {
        var best = 0;
        for (var i = 1; i < values.Length; i++) if (values[i] > values[best]) best = i;
        return best;
    }

    private const string Cyrillic = "абвгдезийклмнопрстуфхыэіј";
    private const string Latin = "abvgdeziiklmnoprstufhieij";

    /// <summary>O modelo conhece 25 línguas e às vezes escreve em letra russa o som que ouviu: "Но Google" era "no Google".</summary>
    internal static string Clean(string text) => InLatin(Regex.Replace(Regex.Replace(text, @"(?<=\p{L})<unk>(?=\p{L})", "-"), @"\s*<unk>", "")).Trim();

    internal static string InLatin(string text) => string.Concat(text.Select(c =>
        Cyrillic.IndexOf(char.ToLowerInvariant(c)) is >= 0 and var i ? char.IsUpper(c) ? char.ToUpperInvariant(Latin[i]) : Latin[i] : c));

    public void Dispose() { _encoder.Dispose(); _decoder.Dispose(); _joiner.Dispose(); }
}
