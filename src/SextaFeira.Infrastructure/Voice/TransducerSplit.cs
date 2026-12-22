using System.Text;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O Parakeet brasileiro vem com o decodificador e o juntador num arquivo só, e o sherpa-onnx os quer separados.
/// Mexe direto no protobuf do ONNX: só a ligação entre as peças muda, os pesos são copiados como estão.
/// </summary>
internal static class TransducerSplit
{
    private readonly record struct Field(int Number, int Wire, ulong Value, ReadOnlyMemory<byte> Data);
    private sealed record Node(ReadOnlyMemory<byte> Raw, string[] Inputs, string[] Outputs);

    private const string Prediction = "/decoder/dec_rnn/lstm/Squeeze_1_output_0"; // saída do decodificador
    private const string JointInput = "/joint/Transpose_1_output_0";             // onde o juntador a recebia

    private static readonly (string Key, string Value)[] Tags =
    [
        ("vocab_size", "8192"), ("normalize_type", "per_feature"), ("pred_rnn_layers", "2"), ("pred_hidden", "640"),
        ("subsampling_factor", "8"), ("model_type", "EncDecRNNTBPEModel"), ("version", "2"), ("model_author", "NeMo"), ("feat_dim", "128"),
        // É pelo "tdt" deste endereço que o sherpa-onnx escolhe o decodificador. Sem ele, encerra o programa inteiro.
        ("url", "https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3"),
    ];

    public static (byte[] Decoder, byte[] Joiner) Split(byte[] combined)
    {
        var model = Read(combined);
        var graph = Read(model.Single(f => f.Number == 7).Data);
        var nodes = graph.Where(f => f.Number == 1).Select(f => ToNode(f.Data)).ToList();
        var weights = graph.Where(f => f.Number == 5).ToDictionary(f => Name(f.Data, 8), f => f.Data);
        var ports = graph.Where(f => f.Number is 11 or 12).ToDictionary(f => Name(f.Data, 1), f => f.Data);
        if (!nodes.Any(n => n.Outputs.Contains(Prediction)) || !nodes.Any(n => n.Outputs.Contains(JointInput)))
            throw new InvalidDataException("O modelo não tem o formato esperado.");

        bool InJoint(Node n) => n.Outputs.Any(o => o.StartsWith("/joint/", StringComparison.Ordinal) || o == "outputs");
        var link = Port("decoder_outputs", "b", 640, "t");

        byte[] Build(IEnumerable<ReadOnlyMemory<byte>> body, ReadOnlyMemory<byte>[] inputs, ReadOnlyMemory<byte>[] outputs)
        {
            var list = body.ToList();
            var used = list.SelectMany(b => ToNode(b).Inputs).ToHashSet();
            var g = new MemoryStream();
            foreach (var n in list) Put(g, 1, n.Span);
            Put(g, 2, "g"u8);
            foreach (var (name, data) in weights) if (used.Contains(name)) Put(g, 5, data.Span);
            foreach (var i in inputs) Put(g, 11, i.Span);
            foreach (var o in outputs) Put(g, 12, o.Span);
            var m = new MemoryStream();
            foreach (var f in model.Where(f => f.Number != 7)) if (f.Wire == 0) PutNumber(m, f.Number, f.Value); else Put(m, f.Number, f.Data.Span);
            Put(m, 7, g.ToArray());
            return m.ToArray();
        }

        return (
            Build([.. nodes.Where(n => !InJoint(n)).Select(n => n.Raw), Transpose(Prediction, "decoder_outputs", 1, 2, 0)],
                [ports["targets"], ports["target_length"], ports["input_states_1"], ports["input_states_2"]],
                [link, ports["prednet_lengths"], ports["output_states_1"], ports["output_states_2"]]),
            Build([Transpose("decoder_outputs", JointInput, 0, 2, 1), .. nodes.Where(n => InJoint(n) && !n.Outputs.Contains(JointInput)).Select(n => n.Raw)],
                [ports["encoder_outputs"], link], [ports["outputs"]]));
    }

    /// <summary>Etiquetas que o sherpa-onnx lê no codificador. Em protobuf, basta acrescentar no fim do arquivo.</summary>
    public static byte[] EncoderTags()
    {
        var all = new MemoryStream();
        foreach (var (key, value) in Tags)
        {
            var entry = new MemoryStream();
            Put(entry, 1, Encoding.UTF8.GetBytes(key));
            Put(entry, 2, Encoding.UTF8.GetBytes(value));
            Put(all, 14, entry.ToArray());
        }
        return all.ToArray();
    }

    private static Node ToNode(ReadOnlyMemory<byte> raw)
    {
        var fields = Read(raw);
        string[] Texts(int n) => [.. fields.Where(f => f.Number == n).Select(f => Encoding.UTF8.GetString(f.Data.Span))];
        return new(raw, Texts(1), Texts(2));
    }

    private static string Name(ReadOnlyMemory<byte> message, int field) => Encoding.UTF8.GetString(Read(message).First(f => f.Number == field).Data.Span);

    private static ReadOnlyMemory<byte> Transpose(string from, string to, params int[] order)
    {
        var attribute = new MemoryStream();
        Put(attribute, 1, "perm"u8);
        foreach (var axis in order) PutNumber(attribute, 8, (ulong)axis);
        PutNumber(attribute, 20, 7); // lista de inteiros
        var node = new MemoryStream();
        Put(node, 1, Encoding.UTF8.GetBytes(from));
        Put(node, 2, Encoding.UTF8.GetBytes(to));
        Put(node, 3, "ligacao"u8);
        Put(node, 4, "Transpose"u8);
        Put(node, 5, attribute.ToArray());
        return node.ToArray();
    }

    private static ReadOnlyMemory<byte> Port(string name, params object[] sizes)
    {
        var shape = new MemoryStream();
        foreach (var size in sizes)
        {
            var dimension = new MemoryStream();
            if (size is int n) PutNumber(dimension, 1, (ulong)n); else Put(dimension, 2, Encoding.UTF8.GetBytes((string)size));
            Put(shape, 1, dimension.ToArray());
        }
        var (tensor, type, port) = (new MemoryStream(), new MemoryStream(), new MemoryStream());
        PutNumber(tensor, 1, 1); // float
        Put(tensor, 2, shape.ToArray());
        Put(type, 1, tensor.ToArray());
        Put(port, 1, Encoding.UTF8.GetBytes(name));
        Put(port, 2, type.ToArray());
        return port.ToArray();
    }

    private static List<Field> Read(ReadOnlyMemory<byte> message)
    {
        var (fields, at) = (new List<Field>(), 0);
        ulong Number()
        {
            ulong value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                var b = message.Span[at++];
                value |= (ulong)(b & 127) << shift;
                if (b < 128) return value;
            }
            throw new InvalidDataException("Número inválido no modelo.");
        }
        while (at < message.Length)
        {
            var key = Number();
            var (number, wire) = ((int)(key >> 3), (int)(key & 7));
            if (wire == 0) { fields.Add(new(number, wire, Number(), default)); continue; }
            var size = wire switch { 2 => checked((int)Number()), 5 => 4, 1 => 8, _ => throw new InvalidDataException("Campo desconhecido no modelo.") };
            fields.Add(new(number, wire, 0, message.Slice(at, size)));
            at += size;
        }
        return fields;
    }

    private static void Varint(Stream to, ulong value)
    {
        for (; value > 127; value >>= 7) to.WriteByte((byte)(value | 128));
        to.WriteByte((byte)value);
    }

    private static void PutNumber(Stream to, int field, ulong value) { Varint(to, (ulong)field << 3); Varint(to, value); }

    private static void Put(Stream to, int field, ReadOnlySpan<byte> data) { Varint(to, (ulong)field << 3 | 2); Varint(to, (ulong)data.Length); to.Write(data); }
}
