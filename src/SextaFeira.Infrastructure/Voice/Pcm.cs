namespace SextaFeira.Infrastructure.Voice;

/// <summary>Conversões de áudio PCM 16-bit mono.</summary>
internal static class Pcm
{
    public static float[] ToFloat(ReadOnlySpan<byte> pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (short)(pcm[2 * i] | (pcm[2 * i + 1] << 8)) / 32768f;
        return samples;
    }

    public static byte[] FromFloat(ReadOnlySpan<float> samples)
    {
        var pcm = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
            BitConverter.TryWriteBytes(pcm.AsSpan(2 * i), (short)(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue));
        return pcm;
    }

    /// <summary>Muda a taxa por interpolação, com a média dos vizinhos antes: sem ela, os agudos virariam ruído.</summary>
    public static byte[] Resample(ReadOnlySpan<byte> pcm, int from, int to)
    {
        var input = ToFloat(pcm);
        if (from == to || input.Length < 3) return pcm.ToArray();
        var smooth = new float[input.Length];
        for (var i = 0; i < input.Length; i++) smooth[i] = (input[Math.Max(0, i - 1)] + 2 * input[i] + input[Math.Min(input.Length - 1, i + 1)]) / 4;
        var output = new float[(int)((long)input.Length * to / from)];
        for (var i = 0; i < output.Length; i++)
        {
            var at = (double)i * from / to;
            var k = Math.Min((int)at, input.Length - 2);
            output[i] = (float)(smooth[k] + (smooth[k + 1] - smooth[k]) * (at - k));
        }
        return FromFloat(output);
    }

    /// <summary>Refaz o cabeçalho no tamanho que a tela espera: cada aparelho escreve o seu. Nulo se não é som de 16 bits, um canal.</summary>
    public static byte[]? PlainWav(byte[] file)
    {
        if (file.Length < 44 || !file.AsSpan(0, 4).SequenceEqual("RIFF"u8)) return null;
        var rate = 0;
        for (var at = 12; at + 8 <= file.Length;)
        {
            var name = file.AsSpan(at, 4);
            var size = BitConverter.ToInt32(file, at + 4);
            var start = at + 8;
            if (name.SequenceEqual("fmt "u8) && size >= 16 && start + 16 <= file.Length)
            {
                if (BitConverter.ToInt16(file, start + 2) != 1 || BitConverter.ToInt16(file, start + 14) != 16) return null;
                rate = BitConverter.ToInt32(file, start + 4);
            }
            if (name.SequenceEqual("data"u8))
            {
                var length = (size > 0 ? Math.Min(size, file.Length - start) : file.Length - start) & ~1;
                return rate > 0 && length > 0 ? ToWav(file[start..(start + length)], rate) : null;
            }
            if (size < 0) return null;
            at = start + size + (size & 1);
        }
        return null;
    }

    public static byte[] ToWav(byte[] pcm, int sampleRate)
    {
        using var ms = new MemoryStream(44 + pcm.Length);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(sampleRate); w.Write(sampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
        return ms.ToArray();
    }
}
