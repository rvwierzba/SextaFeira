using SextaFeira.Application.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O ouvido das outras línguas: o Parakeet v3 original, que conhece 25. O brasileiro ouve melhor o português, mas de tão
/// ajustado traduz sozinho: "ask not what your country" virava "não pergunte o que seu país". Licença CC BY 4.0.
/// </summary>
internal static class WorldEar
{
    private const string Source = "https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx/resolve/14bad591109f9512ad41f964d38c55b3c5d4a67e/";
    public static readonly IReadOnlyList<ModelFile> Files =
    [
        Part("encoder-model.int8.onnx", 636_386_400, "9aae7296cc0207f48dab8f983a8a359ec21cf7bdc224d0e70af1a817681cc441"),
        Part("decoder_joint-model.int8.onnx", 23_543_873, "4a4a463225c6fb65618ce2d26b4a38e825a372a170b7dcbc1cd23a3e6d6dc5b0"),
        Part("vocab.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
    ];
    private static ModelFile Part(string name, long size, string sha256) => new("parakeet-v3", name, Source + name, size, sha256);

    public static string Folder => Path.Combine(DataPaths.Models, "parakeet-tdt-0.6b-v3-int8");
    public static long Size => Files.Sum(f => f.Size);
    public static long Downloaded => Parakeet.IsPrepared(Folder) ? Size : Files.Sum(f => ModelDownloader.Downloaded(f, Folder));

    /// <summary>Os dois ouviram a mesma fala. Em português vale o brasileiro; em outra língua, o original.</summary>
    public static (string Text, string Language) Choose(string brazilian, string world, string before)
    {
        var language = SpokenLanguage.Detect(world, before);
        return (SpokenLanguage.IsPortuguese(language) ? brazilian : world, language);
    }
}
