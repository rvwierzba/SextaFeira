using System.Threading.Channels;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Voice;

/// <summary>A voz que já vem no aparelho (a do Google, no Android).</summary>
public interface ISystemVoice
{
    /// <returns>O arquivo WAV da frase; nulo se não tem voz para a língua ou se falhou.</returns>
    Task<byte[]?> SpeakAsync(string text, string language, CancellationToken ct);
    /// <summary>Abre a tela do aparelho que baixa vozes. Falso se ele não tem uma.</summary>
    bool OpenInstaller();
}

/// <summary>A Erinome, a não ser que a pessoa tenha escolhido a voz do aparelho. Se a escolhida falhar, a frase sai na Erinome.</summary>
public sealed class ChosenVoice(ITextToSpeech erinome, Func<ISystemVoice?> chosen) : ITextToSpeech
{
    public string Status => erinome.Status;

    public ChannelReader<byte[]> Speak(string text, CancellationToken ct = default, string language = "pt")
    {
        if (chosen() is not { } voice) return erinome.Speak(text, ct, language);
        var output = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true, SingleWriter = true });
        _ = Task.Run(async () =>
        {
            try
            {
                byte[]? wav = null;
                try { wav = await voice.SpeakAsync(text, language, ct) is { } file ? Pcm.PlainWav(file) : null; }
                catch (Exception) when (!ct.IsCancellationRequested) { }
                if (wav != null) output.Writer.TryWrite(wav);
                else await foreach (var piece in erinome.Speak(text, ct, language).ReadAllAsync(ct)) output.Writer.TryWrite(piece);
            }
            catch (OperationCanceledException) { }
            finally { output.Writer.TryComplete(); }
        }, CancellationToken.None);
        return output.Reader;
    }
}
