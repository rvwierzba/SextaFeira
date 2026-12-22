namespace SextaFeira.Application.Agent;

/// <summary>
/// O que muda de um modelo local para outro. O compacto (LFM3 1.7B, para o celular) acerta as ferramentas, mas se perde com
/// instrução longa, variação alta e decisões de "é comigo?": sem este perfil, falava coisas sem sentido ou se calava.
/// </summary>
public sealed record ModelProfile(bool Compact, double ChatTemperature, double TaskTemperature)
{
    private static readonly ModelProfile Standard = new(false, 0.7, 0.3);
    private static readonly ModelProfile Small = new(true, 0.1, 0.1); // variação recomendada pelo fabricante

    public static ModelProfile For(string? model) =>
        model != null && model.Contains("lfm", StringComparison.OrdinalIgnoreCase) ? Small : Standard;
}
