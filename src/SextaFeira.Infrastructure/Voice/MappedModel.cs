using System.Text;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O ONNX Runtime copia os pesos do arquivo para a memória. Aqui o modelo vira um mapa pequeno que aponta para dentro do
/// arquivo original: o sistema lê os pesos direto do disco e pode soltá-los quando faltar memória, sem fechar o aplicativo.
/// </summary>
internal static class MappedModel
{
    private const int Small = 4096; // abaixo disto não compensa: fica no mapa

    /// <summary>O caminho a abrir. Cria o mapa na primeira vez, ao lado do modelo.</summary>
    public static string For(string onnx)
    {
        var map = $"{onnx}.{new FileInfo(onnx).Length}.mapa";
        if (File.Exists(map)) return map;
        using (var model = new Source(File.OpenRead(onnx)))
        {
            var output = new MemoryStream();
            foreach (var f in model.Fields(0, model.Length))
                if (f is { Number: 7, Wire: 2 }) Put(output, 7, Graph(model, f, Path.GetFileName(onnx))); else output.Write(model.Read(f.Start, f.End - f.Start));
            File.WriteAllBytes(map + ".tmp", output.ToArray());
        }
        File.Move(map + ".tmp", map, overwrite: true);
        return map;
    }

    private static byte[] Graph(Source model, Field graph, string file)
    {
        var output = new MemoryStream();
        foreach (var f in model.Fields(graph.Data, graph.End))
            if (f is { Number: 5, Wire: 2 } && f.End - f.Data > Small) Put(output, 5, Weights(model, f, file));
            else if (f is { Number: 1, Wire: 2 } && f.End - f.Data > Small && Constant(model, f) is { } constant) Put(output, 5, Weights(model, constant.Value, file, constant.Name));
            else output.Write(model.Read(f.Start, f.End - f.Start));
        return output.ToArray();
    }

    /// <summary>Um peso escrito como nó "Constant" (o Parakeet tem um de 41 MB) vira peso comum, com o nome da saída.</summary>
    private static (Field Value, byte[] Name)? Constant(Source model, Field node)
    {
        var fields = model.Fields(node.Data, node.End).ToList();
        if (fields.FirstOrDefault(f => f.Number == 4) is not { Number: 4 } type || Encoding.UTF8.GetString(model.Read(type.Data, type.End - type.Data)) != "Constant") return null;
        var (output, attribute) = (fields.First(f => f.Number == 2), fields.First(f => f.Number == 5));
        return model.Fields(attribute.Data, attribute.End).FirstOrDefault(f => f.Number == 5) is { Number: 5 } value ? (value, model.Read(output.Data, output.End - output.Data)) : null;
    }

    private static byte[] Weights(Source model, Field tensor, string file, byte[]? name = null)
    {
        var output = new MemoryStream();
        var fields = model.Fields(tensor.Data, tensor.End).ToList();
        var outside = fields.Any(f => f.Number == 9 && f.End - f.Data >= Small);
        foreach (var f in fields)
        {
            if (outside && f.Number is (13 or 14) || name != null && f.Number == 8) continue; // onde os dados estavam: valeria no lugar do endereço novo
            if (f.Number != 9 || f.End - f.Data < Small) { output.Write(model.Read(f.Start, f.End - f.Start)); continue; }
            foreach (var (key, value) in new[] { ("location", file), ("offset", f.Data.ToString()), ("length", (f.End - f.Data).ToString()) })
            {
                var entry = new MemoryStream();
                Put(entry, 1, Encoding.UTF8.GetBytes(key));
                Put(entry, 2, Encoding.UTF8.GetBytes(value));
                Put(output, 13, entry.ToArray());
            }
            output.Write([14 << 3, 1]); // os dados estão em outro arquivo
        }
        if (name != null) Put(output, 8, name);
        return output.ToArray();
    }

    private static void Put(Stream to, int field, byte[] data)
    {
        Varint(to, (ulong)field << 3 | 2);
        Varint(to, (ulong)data.Length);
        to.Write(data);
    }

    private static void Varint(Stream to, ulong value)
    {
        for (; value > 127; value >>= 7) to.WriteByte((byte)(value | 128));
        to.WriteByte((byte)value);
    }

    /// <param name="Start">Onde o campo começa, com a etiqueta.</param>
    /// <param name="Data">Onde começa o conteúdo.</param>
    private readonly record struct Field(int Number, int Wire, long Start, long Data, long End);

    private sealed class Source(FileStream file) : IDisposable
    {
        public long Length => file.Length;

        public IEnumerable<Field> Fields(long from, long to)
        {
            for (var at = from; at < to;)
            {
                var start = at;
                file.Position = at;
                var key = Number();
                var wire = (int)(key & 7);
                var size = wire switch { 0 => Skip(), 1 => 8, 2 => (long)Number(), 5 => 4, _ => throw new InvalidDataException("Campo desconhecido no modelo.") };
                var data = wire == 0 ? file.Position - size : file.Position;
                at = data + size;
                if (at > to) throw new InvalidDataException("Modelo incompleto.");
                yield return new((int)(key >> 3), wire, start, data, at);
            }
        }

        public byte[] Read(long from, long size)
        {
            var bytes = new byte[size];
            file.Position = from;
            file.ReadExactly(bytes);
            return bytes;
        }

        private long Skip() { var from = file.Position; Number(); return file.Position - from; }

        private ulong Number()
        {
            ulong value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                var b = file.ReadByte();
                if (b < 0) break;
                value |= (ulong)(b & 127) << shift;
                if (b < 128) return value;
            }
            throw new InvalidDataException("Número inválido no modelo.");
        }

        public void Dispose() => file.Dispose();
    }
}
