
namespace SextaFeira.Application.Agent;

public enum GateAction
{
    /// <summary>Não é com a assistente (conversa paralela, eco, TV).</summary>
    Ignore,
    /// <summary>Só chamou pelo nome: confirma que está ouvindo.</summary>
    Acknowledge,
    /// <summary>Mandou parar de falar / cancelar.</summary>
    Stop,
    /// <summary>Continuação da frase anterior, cortada por uma pausa: junta com o pedido em andamento.</summary>
    Continue,
    /// <summary>Pedido novo.</summary>
    Respond,
}

/// <param name="Addressed">True se chamou pelo nome; false se veio pela janela de continuação (o modelo ainda pode decidir que não era com ela).</param>
public sealed record GateDecision(GateAction Action, string Text, bool Addressed = false, string? Reason = null);

public sealed record GateContext(
    IReadOnlyList<string> WakeWords,
    bool RequireWakeWord,
    bool InFollowUpWindow,
    bool TurnActive,
    /// <summary>O turno em andamento é deste dispositivo, começou há poucos segundos e ainda não falou nada.</summary>
    bool CanContinueTurn,
    /// <summary>O que a assistente está falando agora no alto-falante (vazio se está em silêncio).</summary>
    string SpokenNow,
    /// <summary>A gravação começou enquanto o alto-falante deste dispositivo tocava a voz dela.</summary>
    bool HeardOverSpeaker = false,
    /// <summary>A conversa em andamento é com este dispositivo (é a vez dela, ou ela acabou de falar por ele).</summary>
    bool InConversation = false,
    /// <summary>A janela já fechou, mas a última resposta dela por este dispositivo foi há pouco.</summary>
    bool RecentConversation = false,
    /// <summary>A última fala ignorada, se foi agora há pouco.</summary>
    string LastIgnored = "",
    /// <summary>Há uma página aberta na janela dela, e a fala é um pedido sobre ela ("desce", "clica em esportes").</summary>
    bool ForPage = false);

/// <summary>Decide, sem LLM e de forma testável, o que fazer com cada fala transcrita.</summary>
public static class ConversationGate
{
    private static readonly HashSet<string> StopPhrases =
    [
        "para", "pare", "parar", "para para", "pode parar", "para ai", "para por favor", "chega", "ta bom chega", "cancela", "cancelar",
        "cancela isso", "silencio", "quieta", "fica quieta", "cala a boca", "deixa", "deixa pra la", "deixa quieto", "esquece",
        "espera", "espera ai", "stop", "ja chega", "nao precisa",
    ];

    public static GateDecision Decide(string heard, GateContext c)
    {
        var text = heard.Trim();
        var hasWake = WakeWord.TryStrip(text, c.WakeWords, out var command);
        var stop = StopPhrases.Contains(WakeWord.Normalize(hasWake ? command : text));

        // "Para" / "Sexta-Feira, para": vale mesmo por cima da voz dela, por isso vem antes do filtro de eco.
        if (stop && (c.TurnActive || c.SpokenNow.Length > 0)) return new(GateAction.Stop, text, hasWake);

        if (IsEcho(text, c.SpokenNow)) return new(GateAction.Ignore, text, Reason: "eco da própria voz");

        if (hasWake)
            return command.Length == 0 || WakeWord.IsOnlyFiller(command)
                ? new(GateAction.Acknowledge, text, true)
                : new(GateAction.Respond, command, true);

        // Quem está lendo uma página não repete o nome dela a cada rolagem.
        if (c.ForPage && Resemblance(WakeWord.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries), c.SpokenNow) < 0.35) return new(GateAction.Respond, text, Addressed: true);

        if (c.TurnActive && c.CanContinueTurn && !c.HeardOverSpeaker) return new(GateAction.Continue, text);

        if (c.TurnActive || c.HeardOverSpeaker)
        {
            // Quem já está conversando pode emendar outra frase por cima, sem repetir o nome. Só não vale o que lembra a
            // fala dela (eco mal transcrito a faria conversar sozinha) nem palavras soltas ("aham", "é").
            var words = WakeWord.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return c.InConversation && words.Length >= 3 && Resemblance(words, c.SpokenNow) < 0.35
                ? new(GateAction.Respond, text)
                : new(GateAction.Ignore, text, Reason: "falou durante a resposta; diga \"Sexta-Feira\" para interromper");
        }

        // Na conversa em andamento, o que é claramente dirigido a ela não fica para o modelo julgar: ele calava "fiz uma pergunta pra você".
        if (!c.RequireWakeWord || c.InFollowUpWindow) return new(GateAction.Respond, text, Addressed: c.InFollowUpWindow && SpeaksToHer(text));
        // Quem estava conversando não percebe que uma janela fechou: ignorar um "você está conectada?" parece defeito.
        if (c.RecentConversation && SpeaksToHer(text)) return new(GateAction.Respond, text);
        // Repetiu o que foi ignorado: era com ela.
        if (c.LastIgnored.Length > 0 && WakeWord.Normalize(text).Split(' ').Length >= 3 && Parrot.Similar(text, c.LastIgnored)) return new(GateAction.Respond, text);
        return new(GateAction.Ignore, text, Reason: NoWakeWord);
    }

    public const string NoWakeWord = "sem palavra de ativação";

    private static readonly HashSet<string> Openers =
    [
        "me", "qual", "quais", "quanto", "quanta", "quantos", "quantas", "quem", "onde", "quando", "como", "por", "porque", "que", "o que",
        "pesquisa", "procura", "abre", "le", "coloca", "bota", "tira", "anota", "adiciona", "cria", "lembra", "cancela", "conecta", "repete", "explica", "conta", "fala", "manda",
    ];

    /// <summary>Fala dirigida a alguém: tem "você", ou começa como pergunta ou pedido.</summary>
    private static bool SpeaksToHer(string text)
    {
        var w = WakeWord.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return w.Length >= 3 && (w.Any(x => x is "voce" or "vc" or "ce" or "contigo") || Openers.Contains(w[0]) || Openers.Contains($"{w[0]} {w[1]}"));
    }

    /// <summary>Parcela das palavras ouvidas que ela mesma está dizendo, tolerando erros de transcrição.</summary>
    internal static double Resemblance(string[] heard, string spoken)
    {
        var said = WakeWord.Normalize(spoken).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (said.Length == 0 || heard.Length == 0) return 0;
        return heard.Count(h => said.Any(s => WakeWord.EditDistance(h, s) <= Math.Max(h.Length, s.Length) / 3)) / (double)heard.Length;
    }

    /// <summary>Tira do fim da fala o começo da resposta dela, gravado junto ("está me ouvindo? Pode falar.").</summary>
    public static string TrimEcho(string heard, string spoken)
    {
        var said = WakeWord.Normalize(spoken).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var spans = System.Text.RegularExpressions.Regex.Matches(heard, @"[\p{L}\p{N}]+");
        for (var n = Math.Min(said.Length, spans.Count - 1); n >= 2; n--)
            if (spans.TakeLast(n).Select(m => WakeWord.Normalize(m.Value)).SequenceEqual(said.Take(n)))
                return heard[..spans[^n].Index].Trim();
        return heard;
    }

    /// <summary>
    /// O microfone captou o alto-falante? Só compara com o que está sendo dito AGORA e exige uma sequência de
    /// palavras iguais. Respostas curtas ("sim", "o YouTube") nunca são tratadas como eco.
    /// </summary>
    public static bool IsEcho(string heard, string spokenNow)
    {
        if (spokenNow.Length == 0) return false;
        var h = WakeWord.Normalize(heard).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (h.Length < 4) return false;
        var spoken = $" {WakeWord.Normalize(spokenNow)} ";
        var trigrams = h.Length - 2;
        var hits = Enumerable.Range(0, trigrams).Count(i => spoken.Contains($" {h[i]} {h[i + 1]} {h[i + 2]} "));
        return hits >= trigrams * 0.5;
    }
}

/// <summary>
/// Marca que o modelo usa para dizer "essa fala não era comigo". Segura o começo do texto até ter certeza,
/// para a marca nunca ser exibida nem falada.
/// </summary>
public sealed class IgnoreMarker(bool enabled)
{
    public const string Token = "[IGNORAR]";
    private string _held = "";
    private bool _decided = !enabled;

    public bool Ignored { get; private set; }

    /// <summary>Retorna o texto liberado (vazio enquanto ainda não dá para saber).</summary>
    public string Push(string delta)
    {
        if (Ignored) return "";
        if (_decided) return delta;
        _held += delta;
        var t = _held.TrimStart();
        if (t.StartsWith(Token, StringComparison.OrdinalIgnoreCase)) { Ignored = true; return ""; }
        if (Token.StartsWith(t, StringComparison.OrdinalIgnoreCase)) return "";
        return Release();
    }

    public string Flush() => _decided || Ignored ? "" : Release();

    private string Release() { _decided = true; var r = _held; _held = ""; return r; }
}
