using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

// Pedidos para o computador da pessoa: abrir, tocar, criar. O modelo não participa da escolha.
public static partial class Intents
{
    private const string Please = @"(?:(?:ai|pra mim|para mim|pra gente|me|agora|entao) )*";
    private const string Places = @"(?:area de trabalho|desktop|(?:meus )?documentos|downloads|imagens|fotos|videos|musicas|pasta [\w][\w _-]{0,40})";
    private const string Paper = @"(?:documentos?|relatorios?|arquivos?|p\.?d\.?f|word|docx?|markdown|planilhas?|excel|csv|apostila|artigo|curriculo|google docs)";

    [GeneratedRegex(@"\b(?:faz|faca|fazer|cria|crie|criar|gera|gere|gerar|escreve|escreva|escrever|monta|monte|montar|prepara|prepare|preparar|elabora|elabore|redige|exporta|exporte|exportar|salva|salve|transforma|bota|coloca|poe)\b.{0,60}?\b" + Paper + @"\b", Opt)] private static partial Regex Document();
    [GeneratedRegex(@"\b(?:codigo|repositorio|backend|frontend|commit|lista de|lembrete|e-?mails?)\b", Opt)] private static partial Regex NotPaper();
    [GeneratedRegex(@"^" + Please + @"(?:(?:faz|faca|fazer|cria|crie|criar|gera|gere|gerar|produz|monta|quero|inventa) " + Please + @"(?:uma? |o |a )?(?:nova? )?(?:imagem|foto|figura|desenho|ilustracao|logo|logotipo)\b|(?:desenha|desenhe|desenhar) " + Please + @"\w)", Opt)] private static partial Regex Image();

    [GeneratedRegex(@"^(?:cria|crie|criar|faz|faca|fazer) " + Please + @"(?:uma |a )?(?:nova )?pasta(?: nova)?(?<rest>.*)$", Opt)] private static partial Regex Folder();
    [GeneratedRegex(@"^(?:cria|crie|criar|faz|faca|fazer) " + Please + @"(?:n[ao]s?|em) (?:minh[ao]s? |meus? )?(?<place>" + Places + @") uma (?:nova )?pasta(?<rest>.*)$", Opt)] private static partial Regex FolderAfter();
    [GeneratedRegex(@"^,? (?:(?:chamada|com (?:o )?nome(?: de)?|de nome|nomeada) )?(?<name>(?!n[ao]s? |em |dentro ).+?)(?:,? (?:n[ao]s?|em|dentro d[aeo]s?) (?:minh[ao]s? |meus? )?(?<place>" + Places + @"))?$", Opt)] private static partial Regex FolderName();

    [GeneratedRegex(@"^(?:(?:toca|tocar|toque|quero ouvir|quero escutar) " + Please + @"(?<what>.+)|(?:coloca|coloque|bota|poe|solta) " + Please + @"(?<what>.+? (?:pra|para) tocar(?: .*)?|(?:a |uma |umas |o |um )?(?:musicas?|playlist|som) .+|.+ no spotify))$", Opt)] private static partial Regex Play();
    [GeneratedRegex(@"^(?:(?:a|as|o|uma|umas|um|alguma|minha) )?(?:musicas?|som|cancao)(?: (?:d[aeo]s?|chamada))? ?|\s*\b(?:pra|para) tocar\b|\s*\bn[ao] (?:meu )?(?:spotify|youtube)\b", Opt)] private static partial Regex PlayExtra();
    [GeneratedRegex(@"^(?:pausa|pause|pausar|para|pare|parar|continua|continue|despausa|retoma|volta) (?:(?:a|o|de tocar a) )?(?:musica|som|video|playlist)$|^(?:da|dar) (?:o )?(?:play|pause)$", Opt)] private static partial Regex Pause();
    [GeneratedRegex(@"^(?:(?:pula|pular|passa|passar|avanca|troca|muda)(?: (?:a|de|essa|esta|para a|pra))* (?:proxima )?(?:musica|faixa)|(?:toca |vai para |vai pra |pula para |pula pra )?(?:a )?proxima (?:musica|faixa))$", Opt)] private static partial Regex Next();
    [GeneratedRegex(@"^(?:volta|voltar|toca|repete)(?: (?:a|para a|pra))* (?:musica|faixa)(?: anterior| passada)|^(?:a )?(?:musica|faixa) anterior$", Opt)] private static partial Regex Previous();
    [GeneratedRegex(@"^(?<up>aumenta|aumentar|aumente|sobe|subir)?(?<down>abaixa|abaixar|abaixe|baixa|baixar|diminui|diminuir|diminua)? (?<much>.*?)\b(?:o )?(?:volume|som)\b(?<more>.*)$", Opt)] private static partial Regex Volume();
    [GeneratedRegex(@"^(?:muta|mutar|silencia|silenciar|tira|tirar|desliga) (?:o )?(?:som|volume|audio)(?: do computador)?$|^(?:deixa|coloca|bota) no mudo$", Opt)] private static partial Regex Mute();

    [GeneratedRegex(@"^(?:(?:abre|abra|abrir|acessa|acesse|acessar) |entra (?:n[ao] |em )|entre (?:n[ao] |em )|vai (?:pro |para o |n?o )(?=site )|inicia o programa |abre o programa )" + Please + @"(?<what>.+)$", Opt)] private static partial Regex Open();
    [GeneratedRegex(@"^(?:(?:o|a|os|as|um|uma|meu|minha|meus|minhas|ai) )*(?:(?:programa|aplicativo|app)(?: (?:d[aeo]|chamado))? )?|,?(?: (?:aqui )?(?:n[ao]|d[ao]|em) (?:meu |uma |outra |nova )*(?:computador|pc|navegador|tela|aba|janela)(?: nova)?| (?:pra|para) mim| aqui| ai| por favor)+$", Opt)] private static partial Regex OpenExtra();
    // "Abre o e-mail do banco", "abre a issue 12": isso é ler um serviço conectado.
    [GeneratedRegex(@"\b(?:e-?mails?|mensagens?|mensagem|compromissos?|eventos?|listas?|lembretes?|issues?|pull|conversa|codigo)\b(?: .+)|\b(?:primeir|segund|ultim)[ao]s?\b|\bmicrofone\b", Opt)] private static partial Regex NotOpen();
    [GeneratedRegex(@"\b(?:janela|tela|painel|pagina)? ?(?:d[aeo]s? )?(?:servicos|conexoes)(?: conectados)?$", Opt)] private static partial Regex ServicesWindow();
    [GeneratedRegex(@"^(?:quais|quantas|que|me (?:mostra|diz|fala) (?:quais )?)(?: (?:sao|e|as|minhas|suas|a gente|eu|voce|tem|tenho))* (?:skills?|esquils?|habilidades instaladas)\b", Opt)] private static partial Regex SkillsAsk();
    [GeneratedRegex(@"^(?:posta|poste|postar|publica|publique|publicar|compartilha|compartilhe) (?:ai |isso |isto )?(?:n?o|pro) (?:meu )?linked ?in[:,]? (?:(?:que|dizendo|o seguinte|esse texto|este texto)[:,]? )*(?<text>.{3,})$", Opt)] private static partial Regex LinkedIn();

    /// <summary>Antes do teste de dois pedidos: "pesquisa sobre X e me gera um PDF" é um pedido só, e um post pode ter várias frases.</summary>
    private static QuickCommands.Quick? Whole(string text, string original, Func<string, bool> has)
    {
        if (has("linkedin_post") && LinkedIn().Match(text) is { Success: true } post) return Tool("linkedin_post", new { text = Capital(Slice(original, post.Groups["text"]).Trim()) });
        if (has("create_image") && Image().IsMatch(text)) return Tool("create_image", new { request = original });
        if (has("create_document") && !text.StartsWith("abr") && Document().IsMatch(text) && !NotPaper().IsMatch(text) && !Folder().IsMatch(text)) return Tool("create_document", new { request = original });
        return null;
    }

    private static QuickCommands.Quick? OnComputer(string text, string original, Func<string, bool> has)
    {
        if (has("make_folder") && (FolderAfter().Match(text) is { Success: true } f ? f : Folder().Match(text)) is { Success: true } folder)
        {
            var rest = folder.Groups["rest"];
            var name = FolderName().Match(rest.Value);
            if (!name.Success) return new("Qual vai ser o nome da pasta?");
            var place = name.Groups["place"].Success ? name.Groups["place"].Value : folder.Groups["place"].Value;
            return Tool("make_folder", new { name = original.Substring(rest.Index + name.Groups["name"].Index, name.Groups["name"].Length).Trim(' ', '"', '.'), place });
        }
        if (has("list_skills") && SkillsAsk().IsMatch(text)) return Tool("list_skills", new { });
        if (has("media_control") && Media(text) is { } media) return media;
        if (has("play_music") && Play().Match(text) is { Success: true } play) return PlayWhat(Slice(original, play.Groups["what"]));
        if (has("connect_service") && Regex.IsMatch(text, "^(?:abre|abrir|abra|mostra|me mostra) ") && ServicesWindow().IsMatch(text)) return Tool("connect_service", new { service = "" });
        if (has("open_on_computer") && Open().Match(text) is { Success: true } open && !NotOpen().IsMatch(open.Groups["what"].Value)) return OpenWhat(Slice(original, open.Groups["what"]));
        return null;
    }

    private static QuickCommands.Quick? Media(string text)
    {
        static QuickCommands.Quick Do(string action, int steps = 0) => Tool("media_control", new { action, steps });
        if (Pause().IsMatch(text)) return Do("play_pause");
        if (Next().IsMatch(text)) return Do("next");
        if (Previous().IsMatch(text)) return Do("previous");
        if (Mute().IsMatch(text)) return Do("mute");
        if (Volume().Match(text) is not { Success: true } v || v.Groups["up"].Success == v.Groups["down"].Success) return null;
        var how = v.Groups["much"].Value + v.Groups["more"].Value;
        return Do(v.Groups["up"].Success ? "volume_up" : "volume_down", Regex.IsMatch(how, @"\b(?:muito|bastante|bem|tudo|maximo)\b") ? 15 : how.Contains("pouco") ? 3 : 5);
    }

    private static string Without(Regex extra, string original)
    {
        original = original.Trim();
        foreach (var cut in extra.Matches(Fold(original)).Where(m => m.Length > 0).Reverse()) original = original.Remove(cut.Index, cut.Length);
        return original.Trim(' ', ',', '.', '!', '?');
    }

    private static QuickCommands.Quick PlayWhat(string what) =>
        Without(PlayExtra(), what) is { Length: > 1 } query ? Tool("play_music", new { query }) : Tool("media_control", new { action = "play_pause", steps = 0 });

    private static QuickCommands.Quick? OpenWhat(string what)
    {
        var name = Without(OpenExtra(), what);
        name = Regex.Replace(name, @"^(?:site|p[aá]gina) d[aeo] ", "site ", RegexOptions.IgnoreCase);
        return name.Length > 1 ? Tool("open_on_computer", new { what = name }) : null;
    }

    [GeneratedRegex(@"\b(?:toca|tocar|toque|coloca|colocar|coloque|bota|botar|poe|por|ouvir|escutar|rolar|solta|soltar) (?<what>.+)$", Opt)] private static partial Regex AnyPlay();
    [GeneratedRegex(@"\b(?:abre|abrir|abra|entra(?: n[ao])?|entrar(?: n[ao])?|acessa|acessar|inicia|iniciar|executa|roda|rodar) (?<what>.+)$", Opt)] private static partial Regex AnyOpen();

    [GeneratedRegex(@"\b(?:nao|nunca|jamais|proib\w*|sem)\b", Opt)] private static partial Regex Forbids();

    /// <summary>Quando foi o aprendizado que entendeu o assunto: só falta separar o nome da coisa.</summary>
    internal static QuickCommands.Quick? Rest(string topic, string said)
    {
        var (text, original) = Prepare(said);
        if (Forbids().IsMatch(text)) return null; // "te proíbo de abrir meu Gmail" não abre nada
        if (OnComputer(text, original, _ => true) is { } known) return known;
        var m = (topic == "musica" ? AnyPlay() : AnyOpen()).Match(text);
        return !m.Success ? null : topic == "musica" ? PlayWhat(Slice(original, m.Groups["what"])) : NotOpen().IsMatch(m.Groups["what"].Value) ? null : OpenWhat(Slice(original, m.Groups["what"]));
    }
}
