namespace SextaFeira.Infrastructure.Voice;

/// <summary>O som do jeito que os modelos NeMo recebem: 128 faixas mel, um quadro a cada 10 ms, cada faixa normalizada na fala inteira.</summary>
internal static class MelSpectrogram
{
    public const int Bands = 128, Hop = 160;
    private const int Rate = 16000, Size = 512, Window = 400, Bins = Size / 2 + 1;
    private static readonly double[] Hann = [.. Enumerable.Range(0, Window).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Window - 1)))];
    private static readonly (int First, float[] Weights)[] Filters = BuildFilters();

    /// <summary>[faixa, quadro], em sequência.</summary>
    public static float[] Compute(ReadOnlySpan<float> samples, out int frames)
    {
        frames = Math.Max(2, samples.Length / Hop);
        var sound = new float[samples.Length + Size];
        for (var i = 0; i < samples.Length; i++) sound[i + Size / 2] = samples[i] - (i > 0 ? 0.97f * samples[i - 1] : 0);
        var mel = new float[Bands * frames];
        var (re, im, power) = (new double[Size], new double[Size], new double[Bins]);
        for (var t = 0; t < frames; t++)
        {
            Array.Clear(re);
            Array.Clear(im);
            var from = t * Hop + (Size - Window) / 2;
            for (var i = 0; i < Window && from + i < sound.Length; i++) re[i + (Size - Window) / 2] = sound[from + i] * Hann[i];
            Fourier(re, im);
            for (var k = 0; k < Bins; k++) power[k] = re[k] * re[k] + im[k] * im[k];
            for (var b = 0; b < Bands; b++)
            {
                var (first, weights) = Filters[b];
                var sum = 0.0;
                for (var k = 0; k < weights.Length; k++) sum += weights[k] * power[first + k];
                mel[b * frames + t] = (float)Math.Log(sum + Math.Pow(2, -24));
            }
        }
        for (var b = 0; b < Bands; b++)
        {
            var row = mel.AsSpan(b * frames, frames);
            var (mean, spread) = (0.0, 0.0);
            foreach (var v in row) mean += v;
            mean /= frames;
            foreach (var v in row) spread += (v - mean) * (v - mean);
            spread = Math.Sqrt(spread / (frames - 1)) + 1e-5;
            for (var t = 0; t < frames; t++) row[t] = (float)((row[t] - mean) / spread);
        }
        return mel;
    }

    private static readonly (double Cos, double Sin)[] Turns = [.. Enumerable.Range(0, Size / 2).Select(i => (Math.Cos(-2 * Math.PI * i / Size), Math.Sin(-2 * Math.PI * i / Size)))];

    private static void Fourier(double[] re, double[] im)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            var bit = Size >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (re[i], re[j], im[i], im[j]) = (re[j], re[i], im[j], im[i]);
        }
        for (var length = 2; length <= Size; length <<= 1)
            for (var start = 0; start < Size; start += length)
                for (var k = 0; k < length / 2; k++)
                {
                    var (cos, sin) = Turns[k * (Size / length)];
                    var (a, b) = (start + k, start + k + length / 2);
                    var (x, y) = (re[b] * cos - im[b] * sin, re[b] * sin + im[b] * cos);
                    (re[b], im[b]) = (re[a] - x, im[a] - y);
                    (re[a], im[a]) = (re[a] + x, im[a] + y);
                }
    }

    // Escala mel "slaney", a mesma da librosa.
    private static double ToMel(double hz) => hz < 1000 ? hz * 3 / 200 : 15 + Math.Log(hz / 1000) * 27 / Math.Log(6.4);
    private static double ToHz(double mel) => mel < 15 ? mel * 200 / 3 : 1000 * Math.Exp((mel - 15) * Math.Log(6.4) / 27);

    private static (int, float[])[] BuildFilters()
    {
        var edges = Enumerable.Range(0, Bands + 2).Select(i => ToHz(ToMel(Rate / 2.0) * i / (Bands + 1))).ToArray();
        return [.. Enumerable.Range(0, Bands).Select(b =>
        {
            var all = Enumerable.Range(0, Bins).Select(k => (double)k * Rate / Size)
                .Select(f => (float)(Math.Max(0, Math.Min((f - edges[b]) / (edges[b + 1] - edges[b]), (edges[b + 2] - f) / (edges[b + 2] - edges[b + 1]))) * 2 / (edges[b + 2] - edges[b]))).ToArray();
            var first = Math.Max(0, Array.FindIndex(all, w => w > 0));
            return (first, all[first..(Array.FindLastIndex(all, w => w > 0) + 1)]);
        })];
    }
}
