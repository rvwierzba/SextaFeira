using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent.Learning;

/// <param name="Label">Ação, ou "nada".</param>
/// <param name="What">O trecho da fala que diz o quê ("evidências do chitãozinho"). Vazio se não foi dito.</param>
/// <param name="List">Nome da lista, quando a ação é de lista.</param>
/// <param name="Margin">Quanto a marcação do dado ganhou da segunda melhor. Perto de zero, foi quase um empate.</param>
public sealed record ActionGuess(string Label, float Probability, string What, string List, float Margin = 99);

/// <summary>
/// Modelinho especializado em uma tarefa: transformar fala solta em ação com o dado certo. São dois modelos lineares que
/// treinam juntos em poucos segundos no processador, a partir de <c>acoes.txt</c>, e vão prontos no programa (<see cref="Ready"/>):
/// um decide a ação; o outro marca, palavra por palavra, onde está o dado (CRF linear, treinado como perceptron com média).
/// Sem sorteio de verdade: a semente é fixa, então os mesmos exemplos dão sempre o mesmo modelo.
/// </summary>
public sealed partial class ActionModel
{
    public const string None = "nada";
    private const int Bits = 16, MarkBits = 18, Tags = 5; // 0 fora, 1-2 começo e resto do dado, 3-4 começo e resto do nome da lista

    /// <param name="Tag">Uma marca por palavra.</param>
    public sealed record Example(string Label, string[] Words, int[] Tag, float[]? Vector = null);

    private readonly string[] _labels;
    private readonly float[][] _intent;   // por ação
    private readonly float[][] _alone;    // por ação, para quando não há vetor da frase
    private readonly float[][] _sense;    // por ação, sobre o vetor da frase
    private readonly float[] _emit;       // (traço, marca)
    private readonly float[] _step = new float[Tags * Tags];

    private ActionModel(string[] labels) => (_labels, _intent, _alone, _sense, _emit) = (labels, labels.Select(_ => new float[1 << Bits]).ToArray(), labels.Select(_ => new float[1 << Bits]).ToArray(), labels.Select(_ => new float[256]).ToArray(), new float[(1 << MarkBits) * Tags]);

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:['’\-.&][\p{L}\p{N}]+)*|[^\s\p{L}\p{N}]")] private static partial Regex Token();

    // ── Exemplos ─────────────────────────────────────────────────────────────

    /// <summary>"tocar | bota [tim maia] aí": a ação, a frase e o dado entre colchetes; o nome da lista vai entre chaves.</summary>
    public static Example? Parse(string line)
    {
        if (line.Split(" | ", 2) is not [var label, var marked] || label.StartsWith('#')) return null;
        var (words, tags, inside) = (new List<string>(), new List<int>(), 0);
        foreach (Match m in Token().Matches(marked))
        {
            if (m.Value is "[" or "{") { inside = m.Value == "[" ? 1 : 3; continue; }
            if (m.Value is "]" or "}") { inside = 0; continue; }
            words.Add(m.Value);
            tags.Add(inside);
            if (inside is 1 or 3) inside++;
        }
        return new Example(label.Trim(), [.. words], [.. tags]);
    }

    // ── Treino ───────────────────────────────────────────────────────────────

    /// <summary>Vários treinos, cada um numa ordem, e a média dos pesos: o resultado deixa de depender da sorte.</summary>
    public static ActionModel Train(IReadOnlyList<Example> examples, int times, float senseRate = 0.1f)
    {
        var all = Enumerable.Range(0, times).AsParallel().AsOrdered().Select(i => TrainOnce(examples, senseRate: senseRate, seed: 7 + i)).ToArray();
        var parts = all.Select(m => m.Parts().ToArray()).ToArray();
        for (var p = 0; p < parts[0].Length; p++)
            for (var i = 0; i < parts[0][p].Length; i++) parts[0][p][i] = parts.Sum(m => m[p][i]) / times;
        return all[0];
    }

    private static ActionModel TrainOnce(IReadOnlyList<Example> examples, int copies = 4, int rounds = 12, float decay = 2e-6f, float senseRate = 0.1f, int seed = 7)
    {
        var model = new ActionModel([.. examples.Select(e => e.Label).Distinct().Order(StringComparer.Ordinal)]);
        var random = new Random(seed);
        var all = new List<Example>(examples);
        // O mesmo pedido com o dado de outro: aprende a forma da frase, não o nome do cantor.
        var data = examples.Where(e => e.Tag.Contains(1)).GroupBy(e => e.Label).ToDictionary(g => g.Key, g => g.Select(e => e.Words.Where((_, i) => e.Tag[i] is 1 or 2).ToArray()).ToArray());
        foreach (var e in examples.Where(e => e.Tag.Contains(1)))
            for (var c = 0; c < copies; c++) all.Add(Swap(e, data[e.Label][random.Next(data[e.Label].Length)]));

        // Ação com muitos exemplos não engole as outras; as cópias dividem o peso da frase.
        var count = all.GroupBy(e => e.Label).ToDictionary(g => g.Key, g => g.Count());
        var seen = all.Select(e => (Example: e, Label: Array.IndexOf(model._labels, e.Label), Intent: IntentTraits(e.Words), Emit: EmitTraits(e.Words, e.Label),
            Weight: MathF.Sqrt((float)all.Count / count.Count / count[e.Label]))).ToArray();
        var (squares, aloneSquares) = (model._labels.Select(_ => new float[1 << Bits]).ToArray(), model._labels.Select(_ => new float[1 << Bits]).ToArray());
        var senseSquares = model._labels.Select(_ => new float[256]).ToArray();
        var (emitSum, stepSum, time) = (new double[model._emit.Length], new double[Tags * Tags], 0L);
        var p = new float[model._labels.Length];
        for (var round = 0; round < rounds; round++)
        {
            random.Shuffle(seen);
            foreach (var (example, label, intent, emit, weight) in seen)
            {
                // A ação: regressão logística com passo que diminui para o que já apareceu muito (AdaGrad).
                model.Scores(intent, null, p);
                for (var k = 0; k < p.Length; k++) Learn(model._alone[k], aloneSquares[k], (p[k] - (k == label ? 1 : 0)) * weight / MathF.Sqrt(intent.Length));
                if (example.Vector != null) model.Scores(intent, example.Vector, p);
                for (var k = 0; k < p.Length && example.Vector != null; k++)
                {
                    Learn(model._intent[k], squares[k], (p[k] - (k == label ? 1 : 0)) * weight / MathF.Sqrt(intent.Length));
                    var v = example.Vector;
                        for (var j = 0; j < v.Length; j++)
                        {
                            var g = (p[k] - (k == label ? 1 : 0)) * weight * v[j] + 1e-4f * model._sense[k][j];
                            senseSquares[k][j] += g * g;
                            model._sense[k][j] -= senseRate * g / (MathF.Sqrt(senseSquares[k][j]) + 1e-3f);
                        }
                }
                void Learn(float[] w, float[] square, float error)
                {
                    foreach (var f in intent)
                    {
                        var g = error + decay * w[f];
                        square[f] += g * g;
                        w[f] -= 0.35f * g / (MathF.Sqrt(square[f]) + 1e-3f);
                    }
                }
                // O dado: compara a melhor marcação com a certa e corrige a diferença.
                time++;
                if (example.Label == None) continue;
                var (guess, _) = model.Mark(emit);
                for (var i = 0; i < guess.Length; i++)
                {
                    if (guess[i] != example.Tag[i])
                        foreach (var f in emit[i]) { Add(f * Tags + example.Tag[i], 1); Add(f * Tags + guess[i], -1); }
                    if (i == 0) continue;
                    var (right, wrong) = (example.Tag[i - 1] * Tags + example.Tag[i], guess[i - 1] * Tags + guess[i]);
                    if (right == wrong) continue;
                    model._step[right]++; stepSum[right] += time;
                    model._step[wrong]--; stepSum[wrong] -= time;
                }
                void Add(int at, float value) { model._emit[at] += value; emitSum[at] += value * time; }
            }
        }
        // A média de todas as versões do treino erra menos do que a última.
        for (var i = 0; i < emitSum.Length; i++) model._emit[i] -= (float)(emitSum[i] / time);
        for (var i = 0; i < stepSum.Length; i++) model._step[i] -= (float)(stepSum[i] / time);
        return model;
    }

    private static Example Swap(Example e, string[] data)
    {
        var (from, to) = (Array.IndexOf(e.Tag, 1), Array.FindLastIndex(e.Tag, t => t is 1 or 2));
        return e with { Words = [.. e.Words[..from], .. data, .. e.Words[(to + 1)..]], Tag = [.. e.Tag[..from], .. data.Select((_, i) => i == 0 ? 1 : 2), .. e.Tag[(to + 1)..]] };
    }

    // ── Arquivo ──────────────────────────────────────────────────────────────

    /// <summary>Só os pesos que contam, cada um em um byte: o modelo treinado no computador vai pronto para todos os aparelhos.</summary>
    public void Save(Stream to)
    {
        using var w = new BinaryWriter(new System.IO.Compression.BrotliStream(to, System.IO.Compression.CompressionLevel.SmallestSize));
        w.Write(_labels.Length);
        foreach (var l in _labels) w.Write(l);
        foreach (var part in Parts())
        {
            var scale = part.Max(Math.Abs) / 127;
            var kept = Enumerable.Range(0, part.Length).Where(i => scale > 0 && MathF.Abs(part[i]) >= scale).ToList();
            w.Write(scale);
            w.Write(kept.Count);
            var last = 0;
            foreach (var i in kept) { w.Write7BitEncodedInt(i - last); last = i; }
            foreach (var i in kept) w.Write((sbyte)MathF.Round(part[i] / scale));
        }
    }

    public static ActionModel Load(Stream from)
    {
        using var r = new BinaryReader(new System.IO.Compression.BrotliStream(from, System.IO.Compression.CompressionMode.Decompress));
        var labels = new string[r.ReadInt32()];
        for (var i = 0; i < labels.Length; i++) labels[i] = r.ReadString();
        var model = new ActionModel(labels);
        foreach (var part in model.Parts())
        {
            var scale = r.ReadSingle();
            var at = new int[r.ReadInt32()];
            var last = 0;
            for (var i = 0; i < at.Length; i++) at[i] = last += r.Read7BitEncodedInt();
            foreach (var i in at) part[i] = r.ReadSByte() * scale;
        }
        return model;
    }

    /// <summary>O que vem com o programa. Refazer depois de mudar os exemplos: Evals --actions --bake.</summary>
    public static ActionModel Ready => Baked.Value;
    private static readonly Lazy<ActionModel> Baked = new(() => Load(typeof(ActionModel).Assembly.GetManifestResourceStream("learning.acoes")!));

    private IEnumerable<float[]> Parts() => [.. _intent, .. _alone, .. _sense, _emit, _step];

    // ── Uso ──────────────────────────────────────────────────────────────────

    public ActionGuess Guess(string said, float[]? vector = null)
    {
        var found = Token().Matches(said);
        var words = found.Select(m => m.Value).ToArray();
        if (words.Length == 0) return new(None, 1, "", "");
        var p = new float[_labels.Length];
        var traits = IntentTraits(words);
        Scores(traits, null, p);
        if (vector != null)
        {
            // As palavras e o sentido votam: cada um erra em frases diferentes.
            var other = new float[_labels.Length];
            Scores(traits, vector, other);
            for (var k = 0; k < p.Length; k++) p[k] = (p[k] + other[k]) / 2;
        }
        var best = Array.IndexOf(p, p.Max());
        if (_labels[best] == None) return new(None, p[best], "", "");
        var (tags, margin) = Mark(EmitTraits(words, _labels[best]));
        return new(_labels[best], p[best], Part(1), Part(3), margin);

        string Part(int first)
        {
            var from = Array.IndexOf(tags, first);
            if (from < 0) return "";
            var to = from;
            while (to + 1 < tags.Length && tags[to + 1] == first + 1) to++;
            return said[found[from].Index..(found[to].Index + found[to].Length)];
        }
    }

    private void Scores(int[] traits, float[]? vector, float[] p)
    {
        var scale = 1 / MathF.Sqrt(traits.Length);
        for (var k = 0; k < p.Length; k++)
        {
            var sum = 0f;
            foreach (var f in traits) sum += (vector == null ? _alone : _intent)[k][f];
            p[k] = sum * scale + (vector == null ? 0 : SoftmaxClassifier.Dot(_sense[k], vector));
        }
        var max = p.Max();
        var total = 0f;
        for (var k = 0; k < p.Length; k++) total += p[k] = MathF.Exp(p[k] - max);
        for (var k = 0; k < p.Length; k++) p[k] /= total;
    }

    /// <summary>A melhor sequência de marcas (Viterbi).</summary>
    private (int[] Tags, float Margin) Mark(int[][] traits)
    {
        var (score, back, ahead, owns) = (new float[traits.Length, Tags], new int[traits.Length, Tags], new float[traits.Length, Tags], new float[traits.Length, Tags]);
        for (var i = 0; i < traits.Length; i++)
            for (var t = 0; t < Tags; t++)
            {
                var own = 0f;
                foreach (var f in traits[i]) own += _emit[f * Tags + t];
                var best = float.MinValue;
                if (i == 0) best = t is 2 or 4 ? -1e6f : 0;
                else
                    for (var b = 0; b < Tags; b++)
                    {
                        if (t is 2 or 4 && b != t && b != t - 1) continue; // o resto só vem depois do começo
                        var s = score[i - 1, b] + _step[b * Tags + t];
                        if (s > best) (best, back[i, t]) = (s, b);
                    }
                score[i, t] = best + (owns[i, t] = own);
            }
        var tags = new int[traits.Length];
        for (var t = 1; t < Tags; t++) if (score[traits.Length - 1, t] > score[traits.Length - 1, tags[^1]]) tags[^1] = t;
        for (var i = traits.Length - 1; i > 0; i--) tags[i - 1] = back[i, tags[i]];
        // De trás para a frente: quanto valeria a melhor marcação se esta palavra tivesse outra marca.
        for (var i = traits.Length - 2; i >= 0; i--)
            for (var t = 0; t < Tags; t++)
            {
                ahead[i, t] = float.MinValue;
                for (var n = 0; n < Tags; n++)
                    if (n is not (2 or 4) || t == n || t == n - 1) ahead[i, t] = Math.Max(ahead[i, t], _step[t * Tags + n] + owns[i + 1, n] + ahead[i + 1, n]);
            }
        var margin = float.MaxValue;
        for (var i = 0; i < traits.Length; i++)
            for (var t = 0; t < Tags; t++)
                if (t != tags[i]) margin = Math.Min(margin, score[i, tags[i]] + ahead[i, tags[i]] - score[i, t] - ahead[i, t]);
        return (tags, margin);
    }

    // ── Traços ───────────────────────────────────────────────────────────────

    private static int[] IntentTraits(string[] words)
    {
        string[] w = ["<", .. words.Select(Intents.Fold).Where(x => char.IsLetterOrDigit(x[0]) || x == "?"), ">"];
        var set = new HashSet<int>();
        for (var i = 0; i < w.Length; i++)
        {
            set.Add(Hash("1", w[i]));
            if (w[i].Length > 4) set.Add(Hash("p", w[i][..4]));
            if (i + 1 < w.Length) set.Add(Hash("2", w[i], w[i + 1]));
            if (i + 2 < w.Length) { set.Add(Hash("3", w[i], w[i + 1], w[i + 2])); set.Add(Hash("s", w[i], w[i + 2])); }
        }
        set.Add(Hash("n", Math.Min(w.Length, 14) / 3 + ""));
        return [.. set.Select(h => h & (1 << Bits) - 1).Distinct()];
    }

    private static int[][] EmitTraits(string[] words, string label)
    {
        var w = words.Select(Intents.Fold).ToArray();
        string At(int i) => i < 0 ? "<" : i >= w.Length ? ">" : w[i];
        return [.. w.Select((x, i) => new[]
        {
            Hash("a", label), Hash("w", label, x), Hash("w-", label, At(i - 1)), Hash("w+", label, At(i + 1)), Hash("w--", label, At(i - 2)), Hash("w++", label, At(i + 2)),
            Hash("w-0", label, At(i - 1), x), Hash("w0+", label, x, At(i + 1)), Hash("w--", label, At(i - 2), At(i - 1)), Hash("w++", label, At(i + 1), At(i + 2)),
            Hash("all", x), Hash("all-", At(i - 1)), Hash("all+", At(i + 1)), Hash("all-0", At(i - 1), x), Hash("all0+", x, At(i + 1)),
            Hash("i", label, Math.Min(i, 3) + ""), Hash("f", label, Math.Min(w.Length - 1 - i, 3) + ""), Hash("e", x.Length > 3 ? x[^3..] : x), Hash("c", x.Length < 4 ? x.Length + "" : "+", char.IsUpper(words[i][0]) + ""),
        })];
    }

    private static int Hash(params ReadOnlySpan<string> parts)
    {
        var h = 2166136261u;
        foreach (var part in parts)
        {
            foreach (var c in part) h = (h ^ c) * 16777619;
            h = (h ^ 31) * 16777619;
        }
        return (int)((h ^ h >> 15) & (1 << MarkBits) - 1); // com mais marcas do que ações: com 16 bits os traços delas se misturavam
    }
}
