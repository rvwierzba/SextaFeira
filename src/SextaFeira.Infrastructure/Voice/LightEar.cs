using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>
/// O ouvido pequeno: FastConformer da NVIDIA só de português, 136 MB em vez de 670. Erra o triplo do <see cref="Parakeet"/>
/// e escreve "e mail" quando ouve "Gmail": serve para começar e para quando falta memória. Licença CC BY-NC 4.0: só uso não comercial.
/// </summary>
public static class LightEar
{
    private const string Source = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-transducer-stt_pt_fastconformer_hybrid_large_pc-int8/resolve/8f00b3b3689a0899c9a0fb84aaf28a534e104432/";
    public static readonly IReadOnlyList<ModelFile> Files =
    [
        Part("encoder.int8.onnx", 131_201_478, "6765b0fbe07f9912b8cc6d330c6cf6a7f98473b08df4d6054c43295da9b48d69"),
        Part("decoder.int8.onnx", 3_382_423, "cbb4384f315043caec22a44e76739cd727a24ff61e0045f9cacf42e4f5e937f6"),
        Part("joiner.int8.onnx", 831_155, "51cc441a2289bf281850106ebdc2d5226caa459fde1510f6f936cc94198369b5"),
        Part("tokens.txt", 795, "c79cd022b6b04e090901e1acce380ad9476bb6a3694112199b835256bb079b9b"),
    ];
    private static ModelFile Part(string name, long size, string sha256) => new("fastconformer-pt", name, Source + name, size, sha256);
    public static string Folder => Path.Combine(DataPaths.Models, "fastconformer-pt-int8");
}
