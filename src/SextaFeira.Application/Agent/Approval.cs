using System.Text.Json;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Confirmação de ações sensíveis. A pergunta e a decisão são do código, nunca do modelo: um texto malicioso
/// lido num e-mail ou numa página não consegue descrever uma coisa e executar outra, nem dizer "sim" no lugar da pessoa.
/// </summary>
public static partial class Approval
{
    private const int SpokenDetails = 4;
    private const int SpokenChars = 90;

    // Só vale como "sim" uma fala feita apenas destas palavras. "Sim, mas troca o assunto" não executa nada.
    private static readonly HashSet<string> Yes =
        ["sim", "pode", "confirmo", "confirma", "confirmado", "confirmar", "claro", "ok", "okay", "manda", "envia", "isso", "beleza", "certeza", "positivo", "aham", "uhum"];
    private static readonly HashSet<string> Filler =
        ["sexta", "feira", "por", "favor", "com", "ser", "ta", "bom", "vai", "ai", "la", "e", "mesmo", "tudo", "certo", "faz", "fazer", "mandar", "enviar", "apagar", "publicar", "salvar", "criar", "obrigado", "obrigada"];

    public static bool IsYes(string text)
    {
        if (text.Contains('?')) return false;
        var words = WakeWord.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is > 0 and <= 8 && words.Any(Yes.Contains) && words.All(w => Yes.Contains(w) || Filler.Contains(w));
    }

    // Só estas palavras: "não, muda o assunto" é outro pedido e segue para o modelo.
    private static readonly HashSet<string> No =
        ["nao", "deixa", "pra", "para", "la", "quieto", "cancela", "cancelar", "esquece", "esquecer", "nada", "precisa", "quero", "melhor", "mais", "isso", "ai", "sexta", "feira", "por", "favor", "obrigado", "obrigada", "valeu"];

    /// <summary>Desistiu da ação que esperava o sim, sem pedir outra coisa.</summary>
    public static bool IsNo(string text) =>
        WakeWord.Normalize(text) is { Length: > 0 } said && !text.Contains('?') && Refusal().IsMatch(said) && said.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(No.Contains);

    /// <summary>Qual opção a pessoa escolheu. Nula se citou duas, recusou ou falou de outra coisa.</summary>
    public static ChoiceOption? Pick(Choice choice, string text)
    {
        var said = WakeWord.Normalize(text);
        var words = said.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || Refusal().IsMatch(said) && (choice.Options.Count > 0 || words.Length <= 4)) return null;
        if (choice.Options.Count == 0) return new ChoiceOption(text.Trim(), "", []); // pergunta aberta: a fala é a resposta
        if (words.Length > 12) return null;
        if (Anyone().IsMatch(said)) return choice.Options[0];
        var picked = choice.Options.Where((o, i) => words.Any(w => o.Heard.Any(h => w.StartsWith(h, StringComparison.Ordinal)) || w == (i switch { 0 => "primeiro", 1 => "segundo", _ => "terceiro" }))).ToList();
        return picked.Count == 1 ? picked[0] : null;
    }

    /// <summary>Resposta curta que não deu para entender: vale perguntar de novo em vez de desistir.</summary>
    public static bool Unclear(string text) => WakeWord.Normalize(text) is { Length: > 0 } said && !text.Contains('?') && said.Split(' ').Length <= 6 && !Refusal().IsMatch(said);

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:nao(?! e mesmo)|nenhum\w*|cancel\w*|esquec\w*|nada|deixa (?:(?:pra|para) (?:la|depois)|quieto))\b")]
    private static partial System.Text.RegularExpressions.Regex Refusal();
    [System.Text.RegularExpressions.GeneratedRegex(@"\btanto faz\b|\bqualquer (?:um|uma)\b|\b(?:voce|vc) (?:que )?(?:escolhe|decide|sabe)\b")]
    private static partial System.Text.RegularExpressions.Regex Anyone();

    /// <summary>Pergunta falada. Diz sempre quem recebe primeiro e avisa quando há mais do que coube na fala.</summary>
    public static string Question(ApprovalRequest request)
    {
        if (request.Choice is { } choice) return choice.Question;
        var details = request.Details;
        var spoken = details.Take(SpokenDetails).Select(d => $"{d.Label}: {Shorten(d.Value)}").ToList();
        var hidden = details.Count > SpokenDetails || details.Take(SpokenDetails).Any(d => d.Value.Length > SpokenChars);
        var text = $"Vou {request.Action}.";
        if (spoken.Count > 0) text += $" {char.ToUpper(spoken[0][0])}{string.Join("; ", spoken)[1..].TrimEnd('.', '!', '?', ' ')}.";
        return $"{text}{(hidden ? " O restante está na tela." : "")} Posso?";
    }

    private static string Shorten(string s) => s.Length <= SpokenChars ? s : s[..SpokenChars] + "...";

    // ── Descrição genérica para ferramentas de serviços conectados ───────────

    private static readonly Dictionary<string, string> Words = new()
    {
        ["send"] = "enviar", ["create"] = "criar", ["add"] = "adicionar", ["delete"] = "apagar", ["remove"] = "remover", ["update"] = "alterar",
        ["edit"] = "alterar", ["reply"] = "responder", ["forward"] = "encaminhar", ["trash"] = "mandar para a lixeira", ["untrash"] = "tirar da lixeira",
        ["mark"] = "marcar", ["respond"] = "responder", ["merge"] = "mesclar", ["push"] = "enviar", ["move"] = "mover", ["duplicate"] = "duplicar",
        ["message"] = "mensagem", ["email"] = "e-mail", ["thread"] = "conversa", ["draft"] = "rascunho", ["event"] = "evento", ["filter"] = "filtro",
        ["label"] = "etiqueta", ["labels"] = "etiquetas", ["page"] = "página", ["pages"] = "páginas", ["comment"] = "comentário", ["issue"] = "issue",
        ["repository"] = "repositório", ["file"] = "arquivo", ["files"] = "arquivos", ["to"] = "para", ["subject"] = "assunto", ["body"] = "texto",
        ["summary"] = "título", ["title"] = "título", ["cc"] = "cópia para", ["bcc"] = "cópia oculta para", ["starttime"] = "início", ["endtime"] = "fim",
        ["attendeeemails"] = "convidados", ["attendees"] = "convidados", ["addedattendeeemails"] = "novos convidados", ["description"] = "descrição", ["location"] = "local",
    };

    // Destino e conteúdo primeiro: é o que a pessoa precisa ouvir antes de dizer "sim".
    private static readonly string[] First =
        ["to", "cc", "bcc", "attendeeEmails", "attendees", "addedAttendeeEmails", "owner", "repo", "subject", "summary", "title", "startTime", "body"];

    private static readonly Dictionary<string, string> Builtin = new()
    {
        ["set_timer"] = "iniciar um timer", ["set_reminder"] = "criar um lembrete", ["cancel_reminder"] = "cancelar um lembrete", ["manage_list"] = "mexer nas suas listas",
        ["remember"] = "guardar na memória", ["forget"] = "apagar da memória", ["web_search"] = "pesquisar na internet", ["read_webpage"] = "abrir um endereço",
        ["open_on_computer"] = "abrir algo no computador", ["play_music"] = "tocar música", ["media_control"] = "controlar a música", ["make_folder"] = "criar uma pasta", ["create_document"] = "criar um documento", ["create_image"] = "gerar uma imagem", ["connect_service"] = "conectar um serviço", ["switch_brain"] = "trocar o modelo de IA",
        ["code_replace"] = "mudar meu código", ["code_write_file"] = "mudar meu código", ["code_build"] = "compilar meu código", ["restart_myself"] = "me reiniciar",
    };

    /// <summary>O que uma ferramenta embutida faz, em português.</summary>
    public static string Name(string tool) => Builtin.GetValueOrDefault(tool, $"usar {tool.Replace('_', ' ')}");

    public static ApprovalRequest Describe(string service, string toolName, JsonElement args)
    {
        var action = string.Join(' ', toolName.Split('_', '-').Where(w => w.Length > 0).Select(Translate));
        var details = args.ValueKind == JsonValueKind.Object
            ? args.EnumerateObject()
                .Where(p => p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                .OrderBy(p => Array.FindIndex(First, f => f.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : First.Length)
                .Select(p => new ApprovalDetail(Translate(p.Name), Flatten(p.Value))).ToList()
            : [];
        return new ApprovalRequest($"{action} pelo {service}", details);
    }

    private static string Translate(string word) => Words.GetValueOrDefault(word.ToLowerInvariant(), word);

    private static string Flatten(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!,
        JsonValueKind.Array when v.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String) => string.Join(", ", v.EnumerateArray().Select(x => x.GetString())),
        _ => v.ToString(),
    };
}
