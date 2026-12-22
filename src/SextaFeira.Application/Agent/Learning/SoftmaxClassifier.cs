namespace SextaFeira.Application.Agent.Learning;

/// <summary>
/// Regressão logística multiclasse sobre os vetores das frases. É pequena de propósito: treina em menos de um segundo no
/// processador e funciona com poucos exemplos, porque o sentido já vem pronto no vetor. Sem sorteio: os mesmos exemplos
/// dão sempre o mesmo modelo.
/// </summary>
public sealed class SoftmaxClassifier
{
    private readonly string[] _labels;
    private readonly float[][] _weights; // por classe; a última posição é o viés

    /// <summary>
    /// Com poucos exemplos o treino sai tímido: acerta 95% dizendo ter 45% de certeza. Este fator, medido na prova,
    /// faz a probabilidade valer o que diz, e só então um limite como 0,5 tem sentido. Não muda qual assunto vence.
    /// </summary>
    public float Sharpness { get; init; } = 1;

    private SoftmaxClassifier(string[] labels, float[][] weights) => (_labels, _weights) = (labels, weights);

    public sealed record Sample(float[] Vector, string Label, float Weight = 1);

    public static SoftmaxClassifier Train(IReadOnlyList<Sample> samples, float sharpness = 1, int steps = 250, float rate = 8f, float decay = 2e-4f)
    {
        var labels = samples.Select(s => s.Label).Distinct().Order(StringComparer.Ordinal).ToArray();
        var size = samples[0].Vector.Length;
        var index = samples.Select(s => Array.IndexOf(labels, s.Label)).ToArray();
        // Classe com muitos exemplos (o que a pessoa mais usa) não pode engolir as outras.
        var perLabel = labels.Select((_, k) => samples.Where((_, i) => index[i] == k).Sum(s => s.Weight)).ToArray();
        var share = samples.Select((s, i) => s.Weight / (perLabel[index[i]] * labels.Length)).ToArray();
        var weights = labels.Select(_ => new float[size + 1]).ToArray();
        var speed = labels.Select(_ => new float[size + 1]).ToArray();
        var gradient = labels.Select(_ => new float[size + 1]).ToArray();
        var p = new float[labels.Length];
        for (var step = 0; step < steps; step++)
        {
            foreach (var g in gradient) Array.Clear(g);
            for (var i = 0; i < samples.Count; i++)
            {
                Probabilities(weights, samples[i].Vector, p);
                for (var k = 0; k < labels.Length; k++)
                {
                    var error = (p[k] - (index[i] == k ? 1 : 0)) * share[i];
                    if (Math.Abs(error) < 1e-9f) continue;
                    AddScaled(gradient[k], samples[i].Vector, error);
                    gradient[k][size] += error;
                }
            }
            for (var k = 0; k < labels.Length; k++)
                for (var j = 0; j <= size; j++)
                {
                    speed[k][j] = 0.9f * speed[k][j] - rate * (gradient[k][j] + (j < size ? decay * weights[k][j] : 0));
                    weights[k][j] += speed[k][j];
                }
        }
        return new SoftmaxClassifier(labels, weights) { Sharpness = sharpness };
    }

    /// <summary>Todas as classes com a probabilidade, da mais provável para a menos.</summary>
    public IReadOnlyList<(string Label, float Probability)> Predict(float[] vector)
    {
        var p = new float[_labels.Length];
        Probabilities(_weights, vector, p, Sharpness);
        return _labels.Select((l, k) => (l, p[k])).OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>O fator que deixa a probabilidade mais fiel nestas frases, que o treino não viu.</summary>
    public static float Calibrate(IReadOnlyList<Sample> unseen, SoftmaxClassifier model) =>
        Enumerable.Range(4, 29).Select(i => i / 4f).MinBy(s => new SoftmaxClassifier(model._labels, model._weights) { Sharpness = s }.Loss(unseen));

    /// <summary>Erro médio (log loss): pune mais quem erra com certeza.</summary>
    public double Loss(IReadOnlyList<Sample> samples) =>
        samples.Average(s => -Math.Log(Math.Max(1e-6, Predict(s.Vector).FirstOrDefault(a => a.Label == s.Label).Probability)));

    private static void Probabilities(float[][] weights, float[] vector, float[] p, float sharpness = 1)
    {
        var max = float.MinValue;
        for (var k = 0; k < p.Length; k++) max = Math.Max(max, p[k] = Dot(weights[k], vector) + weights[k][^1]);
        var sum = 0f;
        for (var k = 0; k < p.Length; k++) sum += p[k] = MathF.Exp((p[k] - max) * sharpness);
        for (var k = 0; k < p.Length; k++) p[k] /= sum;
    }

    internal static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var n = Math.Min(a.Length, b.Length);
        var (sum, i, width) = (System.Numerics.Vector<float>.Zero, 0, System.Numerics.Vector<float>.Count);
        for (; i <= n - width; i += width) sum += new System.Numerics.Vector<float>(a[i..]) * new System.Numerics.Vector<float>(b[i..]);
        var total = System.Numerics.Vector.Sum(sum);
        for (; i < n; i++) total += a[i] * b[i];
        return total;
    }

    private static void AddScaled(Span<float> target, ReadOnlySpan<float> source, float scale)
    {
        var (i, width) = (0, System.Numerics.Vector<float>.Count);
        for (; i <= source.Length - width; i += width)
            (new System.Numerics.Vector<float>(target[i..]) + new System.Numerics.Vector<float>(source[i..]) * scale).CopyTo(target[i..]);
        for (; i < source.Length; i++) target[i] += source[i] * scale;
    }
}
