using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// Pocket TTS (Kyutai) com a voz Erinome: gera a fala em quadros de 80 ms, então o som pode sair antes de a frase terminar.
/// Entradas e saídas dos dois modelos: https://huggingface.co/marcosremar2/pocket-tts-erinome-pt (seção ONNX).
/// </summary>
internal sealed class PocketTts : IDisposable
{
    public const int SampleRate = 24000;
    public const double FrameSeconds = 0.08;
    private const int LatentSize = 32, MimiState = 526720;
    private static readonly long[] VoiceShape = [6, 2, 1, 75, 16, 64];

    private readonly InferenceSession _speech, _decoder;
    private readonly OrtValue _voice;
    private readonly PocketTokenizer _tokenizer;
    private readonly RunOptions _run = new();

    /// <param name="lean">Lê os pesos direto do disco, sem copiar para a memória: para o celular. O áudio é o mesmo.</param>
    public PocketTts(string dir, int threads, bool lean = false)
    {
        using var options = new SessionOptions { IntraOpNumThreads = threads, EnableCpuMemArena = !lean };
        // Sem isto as threads giram à toa entre os quadros e roubam CPU do modelo de conversa, que roda ao mesmo tempo.
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        _tokenizer = new PocketTokenizer(File.ReadAllText(Path.Combine(dir, "tokenizer.json")));
        _speech = new InferenceSession(Open("flow_lm.onnx"), options);
        _decoder = new InferenceSession(Open("mimi_decoder.onnx"), options);
        string Open(string file) => lean ? MappedModel.For(Path.Combine(dir, file)) : Path.Combine(dir, file);
        var voice = new float[VoiceShape.Aggregate(1L, (a, b) => a * b)];
        Buffer.BlockCopy(File.ReadAllBytes(Path.Combine(dir, "voice.bin")), 0, voice, 0, voice.Length * sizeof(float));
        _voice = OrtValue.CreateTensorValueFromMemory(voice, VoiceShape);
    }

    /// <summary>Quadros de 80 ms, na ordem. O mesmo texto gera sempre o mesmo áudio.</summary>
    public IEnumerable<float[]> Generate(string text, CancellationToken ct)
    {
        text = Prepare(text);
        var tokens = _tokenizer.Encode(text);
        var random = new Random(0);
        // Depois do sinal de fim ainda falta o resto da última sílaba.
        var tail = text.Split(' ').Length <= 4 ? 5 : 3;
        var limit = 30 + text.Length * 2; // fala normal: ~1 quadro por letra. Segura o modelo se ele não achar o fim.

        using var noTokens = OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance, Microsoft.ML.OnnxRuntime.Tensors.TensorElementType.Int64, [1, 0]);
        using var noLatent = OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance, Microsoft.ML.OnnxRuntime.Tensors.TensorElementType.Float, [1, 0, LatentSize]);
        using var tokenInput = OrtValue.CreateTensorValueFromMemory(tokens, [1, tokens.Length]);

        var cache = Step(tokenInput, noLatent, _voice, random, out _, out _);
        var state = OrtValue.CreateTensorValueFromMemory(new float[MimiState], [MimiState]);
        var latent = new float[LatentSize];
        Array.Fill(latent, float.NaN); // começo da fala
        try
        {
            var end = -1;
            for (var i = 0; i < limit && (end < 0 || i <= end); i++)
            {
                ct.ThrowIfCancellationRequested();
                using (var input = OrtValue.CreateTensorValueFromMemory(latent, [1, 1, LatentSize]))
                {
                    var next = Step(noTokens, input, cache, random, out latent, out var eos);
                    cache.Dispose();
                    cache = next;
                    if (end < 0 && i >= 6 && eos > -4) end = i + tail;
                }
                yield return Decode(latent, ref state, i);
            }
        }
        finally { cache.Dispose(); state.Dispose(); }
    }

    private OrtValue Step(OrtValue tokens, OrtValue latent, OrtValue cache, Random random, out float[] latentOut, out float eos)
    {
        var noise = new float[LatentSize];
        for (var i = 0; i < noise.Length; i++) // normal com variância 0,3
            noise[i] = (float)(Math.Sqrt(-2 * Math.Log(1 - random.NextDouble()) * 0.3) * Math.Cos(2 * Math.PI * random.NextDouble()));
        using var noiseInput = OrtValue.CreateTensorValueFromMemory(noise, [1, LatentSize]);
        var result = _speech.Run(_run, ["tokens", "latent", "noise", "cache"], [tokens, latent, noiseInput, cache], ["latent_out", "eos", "cache_out"]);
        latentOut = result[0].GetTensorDataAsSpan<float>().ToArray();
        eos = result[1].GetTensorDataAsSpan<float>()[0];
        result[0].Dispose();
        result[1].Dispose();
        return result[2]; // sem copiar: cresce a cada quadro
    }

    private float[] Decode(float[] latent, ref OrtValue state, int frame)
    {
        using var input = OrtValue.CreateTensorValueFromMemory(latent, [1, 1, LatentSize]);
        using var offset = OrtValue.CreateTensorValueFromMemory(new long[] { frame * 16 }, [1]);
        var result = _decoder.Run(_run, ["latent", "state", "offset"], [input, state, offset], ["audio", "state_out"]);
        var audio = result[0].GetTensorDataAsSpan<float>().ToArray();
        result[0].Dispose();
        state.Dispose();
        state = result[1];
        return audio;
    }

    /// <summary>O modelo foi treinado com frases completas: sem maiúscula no começo e pontuação no fim, a entonação sai torta.</summary>
    internal static string Prepare(string text)
    {
        var t = string.Join(' ', text.Replace("\"", "").Replace("“", "").Replace("”", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd(',', ';', ':', '-', '–', '—', ' ');
        if (t.Length == 0) return t;
        t = char.ToUpper(t[0]) + t[1..];
        return t[^1] is '.' or '!' or '?' or '…' ? t : t + ".";
    }

    public void Dispose() { _voice.Dispose(); _speech.Dispose(); _decoder.Dispose(); _run.Dispose(); }
}

/// <summary>Divide o texto em pedaços do vocabulário do modelo (SentencePiece unigram: o caminho de maior pontuação).</summary>
internal sealed class PocketTokenizer
{
    private readonly Dictionary<string, (long Id, double Score)> _pieces = [];
    private readonly int _longest;
    private readonly double _byteScore;

    public PocketTokenizer(string json)
    {
        using var doc = JsonDocument.Parse(json);
        long id = 0;
        foreach (var piece in doc.RootElement.GetProperty("model").GetProperty("vocab").EnumerateArray())
            _pieces.TryAdd(piece[0].GetString()!, (id++, piece[1].GetDouble()));
        _longest = _pieces.Keys.Max(k => k.Length);
        _byteScore = _pieces.Values.Min(p => p.Score) - 10;
    }

    public long[] Encode(string text)
    {
        var t = "▁" + text.Replace(' ', '▁');
        var best = new (double Score, int From, long[] Ids)[t.Length + 1];
        Array.Fill(best, (double.NegativeInfinity, 0, Array.Empty<long>()));
        best[0] = (0, 0, []);
        for (var i = 0; i < t.Length; i++)
        {
            if (double.IsNegativeInfinity(best[i].Score)) continue;
            for (var n = 1; n <= _longest && i + n <= t.Length; n++)
                if (_pieces.TryGetValue(t.Substring(i, n), out var p)) Offer(i, i + n, p.Score, [p.Id]);
            // Letra fora do vocabulário: vai em bytes, como no modelo original.
            var size = char.IsSurrogatePair(t, i) ? 2 : 1;
            if (_pieces.ContainsKey(t.Substring(i, size))) continue;
            Offer(i, i + size, _byteScore, Encoding.UTF8.GetBytes(t.Substring(i, size)).Select(b => _pieces[$"<0x{b:X2}>"].Id).ToArray());
        }
        var ids = new List<long>();
        for (var i = t.Length; i > 0; i = best[i].From) ids.InsertRange(0, best[i].Ids);
        return [.. ids];

        void Offer(int from, int to, double score, long[] with)
        {
            if (best[from].Score + score > best[to].Score) best[to] = (best[from].Score + score, from, with);
        }
    }
}
