namespace SextaFeira.Application.Agent;

/// <summary>
/// Pausa no meio da frase: o microfone entrega dois pedaços. Transcrever cada um sozinho quadruplica os erros (de 2,8%
/// para 11,8% das palavras nas gravações de uso): "Baixaki no Google" vira "Baixa aqui. Quem no Google?". Por isso a
/// fala é ouvida de novo inteira.
/// </summary>
public static class SpokenPieces
{
    private const int MaxBytes = 28 * 32000; // o reconhecedor aceita até uns 30 s de uma vez

    /// <summary>O áudio dos dois pedaços (PCM de 16 bits, 16 kHz), ou nulo se ficar longo demais.</summary>
    public static byte[]? Join(byte[]? first, byte[] second) =>
        first is { Length: > 0 } && first.Length + second.Length <= MaxBytes ? [.. first, .. second] : null;

    /// <summary>O texto da fala inteira. Se a segunda escuta perdeu palavras, ficam os pedaços.</summary>
    public static string Best(string whole, string first, string second)
    {
        var pieces = $"{first} {second}".Trim();
        static int Count(string t) => t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return Count(whole) * 3 >= Count(pieces) * 2 ? whole.Trim() : pieces;
    }
}
