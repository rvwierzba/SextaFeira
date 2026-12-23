using System.Security.Cryptography;
using System.Text;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>
/// Vetores já calculados, guardados no aparelho: os exemplos do aprendizado são os mesmos a cada abertura, e calcular tudo de
/// novo levava dezenas de segundos no celular. Das frases, guarda só a impressão digital, nunca o texto.
/// </summary>
public sealed class VectorCache(string path, Func<string> model)
{
    private const int Max = 3000, KeySize = 16;
    private readonly object _lock = new();
    private readonly Dictionary<string, float[]> _vectors = [];
    private string? _loaded;

    public float[]? Find(string text) { lock (_lock) { Load(); return _vectors.GetValueOrDefault(Key(text)); } }

    public void Keep(IEnumerable<(string Text, float[] Vector)> news)
    {
        lock (_lock)
        {
            Load();
            foreach (var (text, vector) in news) _vectors[Key(text)] = vector;
            foreach (var old in _vectors.Keys.Take(_vectors.Count - Max).ToList()) _vectors.Remove(old);
            try
            {
                using (var to = new BinaryWriter(File.Create(path + ".tmp")))
                {
                    to.Write(_loaded!);
                    to.Write(_vectors.Count);
                    foreach (var (key, vector) in _vectors)
                    {
                        to.Write(Convert.FromHexString(key));
                        to.Write(vector.Length);
                        foreach (var v in vector) to.Write(v);
                    }
                }
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // sem o arquivo, só recalcula
        }
    }

    private void Load()
    {
        var name = model();
        if (_loaded == name) return;
        _loaded = name; // outro modelo, outros vetores
        _vectors.Clear();
        if (!File.Exists(path)) return;
        try
        {
            using var from = new BinaryReader(File.OpenRead(path));
            if (from.ReadString() != name) return;
            var count = from.ReadInt32();
            for (var i = 0; i < count; i++)
            {
                var key = Convert.ToHexString(from.ReadBytes(KeySize));
                var length = from.ReadInt32();
                if (length is < 1 or > 4096) throw new InvalidDataException();
                var vector = new float[length];
                for (var n = 0; n < length; n++) vector[n] = from.ReadSingle();
                _vectors[key] = vector;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { _vectors.Clear(); }
    }

    private static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, KeySize));
}
