using System.Diagnostics;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>O reconhecimento de fala que já vem no aparelho: não ocupa memória do aplicativo.</summary>
public interface ISystemEar
{
    /// <summary>Vê se dá para usar sem mandar o som para fora do aparelho. Nulo se dá; senão, o motivo.</summary>
    Task<string?> PrepareAsync(CancellationToken ct);
    /// <summary>PCM 16-bit mono 16 kHz.</summary>
    Task<string> ListenAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct);
}

/// <summary>
/// Cada fabricante entrega um reconhecedor diferente, e alguns aceitam o pedido e devolvem nada. Por isso ele faz uma prova
/// antes de ser usado: a própria voz dela diz frases conhecidas, e ele precisa entender.
/// </summary>
public static class SystemEarExam
{
    public static readonly string[] Phrases = ["Que horas são agora?", "Me lembra de comprar pão amanhã cedo."];
    private const double Enough = 0.8;
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(2.5);

    /// <returns>Nulo se passou; senão, o motivo.</returns>
    public static async Task<string?> RunAsync(ISystemEar ear, ITextToSpeech voice, CancellationToken ct)
    {
        foreach (var phrase in Phrases)
        {
            var pcm = await SayAsync(voice, phrase, ct);
            if (pcm.Length == 0) return "a voz não gerou a frase da prova";
            var watch = Stopwatch.StartNew();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            string heard;
            try { heard = await ear.ListenAsync(pcm, limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "não respondeu"; }
            if (Alike(phrase, heard) < Enough) return heard.Length == 0 ? "não entendeu nada" : "entendeu errado";
            if (watch.Elapsed > Slow) return $"levou {watch.Elapsed.TotalSeconds:0.0} s";
        }
        return null;
    }

    /// <summary>Parte das palavras da frase que apareceu no que foi ouvido.</summary>
    internal static double Alike(string said, string heard)
    {
        var words = Application.Agent.WakeWord.Normalize(said).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var got = Application.Agent.WakeWord.Normalize(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return words.Length == 0 ? 0 : words.Count(got.Contains) / (double)words.Length;
    }

    private static async Task<byte[]> SayAsync(ITextToSpeech voice, string phrase, CancellationToken ct)
    {
        var pcm = new List<byte>();
        await foreach (var wav in voice.Speak(phrase, ct).ReadAllAsync(ct)) pcm.AddRange(wav.AsSpan(44));
        return Pcm.Resample([.. pcm], PocketTts.SampleRate, 16000);
    }
}
