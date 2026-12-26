using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent.Pages;

/// <summary>Os pedidos sobre a página aberta, entendidos por código. Só vale com a janela aberta: "desce" sem página não é daqui.</summary>
public static partial class PageTalk
{
    public const string Tool = "page_do", Confirm = "page_confirm", Reader = "pagina__ler", Summary = "page_summary";
    /// <summary>O fim das perguntas dela: a resposta seguinte é sobre isto.</summary>
    public const string AskClick = "Clico mesmo?", AskMore = "Continuo?", AskNumber = "Qual número?", AskWhich = "Qual deles?";
    /// <summary>Diz só na tela: "pronto" em voz alta a cada rolagem cansa.</summary>
    public const string Done = "Pronto.";

    private const RegexOptions Opt = RegexOptions.CultureInvariant;
    private const string It = @"(?:(?:a|o|n[ao]|d[ao]|ess[ae]|ness[ae]|dess[ae]|est[ae]|nest[ae])s? )?(?:pagina|site|tela|janela|navegador|noticia|materia|artigo|texto|aba)";
    private const string End = @"(?: (?:ai|aqui|pra mim|para mim|por favor|agora))*$";

    [GeneratedRegex(@"^(?:(?:vai |pode )?(?:desce|desse|desci|descer|desca|rola|rolar|role|abaixa|baixa)(?: mais)?(?: (?:pra|para) baixo)?(?: " + It + @")?(?: (?:pra|para) baixo)?|mais (?:pra|para) baixo)(?: mais)?(?<bit> (?:um )?(?:pouco|pouquinho|tiquinho))?(?: mais)?" + End, Opt)] private static partial Regex Down();
    [GeneratedRegex(@"^(?:(?:vai |pode )?(?:sobe|subir|suba|rola|rolar|role)(?: mais)?(?: (?:pra|para) cima)?(?: " + It + @")?(?: (?:pra|para) cima)?|mais (?:pra|para) cima)(?: mais)?(?<bit> (?:um )?(?:pouco|pouquinho|tiquinho))?(?: mais)?" + End, Opt)] private static partial Regex Up();
    [GeneratedRegex(@"^(?:vai|volta|sobe|ir) (?:pr[ao]|para [ao]|ate [ao]|ao|no) (?:topo|comeco|inicio)(?: d[ae]ss?[ae]? pagina| da pagina| do site)?" + End, Opt)] private static partial Regex Top();
    [GeneratedRegex(@"^(?:vai|desce|ir) (?:pr[ao]|para [ao]|ate [ao]|ao|no) (?:fim|final|rodape)(?: da pagina| do site)?" + End, Opt)] private static partial Regex Bottom();
    [GeneratedRegex(@"^(?:volta|voltar|volte)(?: (?:uma |a |pra |para )?(?:pagina|site|tras|pagina anterior|tela anterior|anterior))?" + End, Opt)] private static partial Regex Back();
    [GeneratedRegex(@"^(?:avanca|avancar|proxima pagina|vai (?:pra|para) (?:a )?proxima pagina)(?: a pagina)?" + End, Opt)] private static partial Regex Forward();
    [GeneratedRegex(@"^(?:recarrega|recarregar|atualiza|atualizar)(?: " + It + ")?" + End, Opt)] private static partial Regex Reload();
    [GeneratedRegex(@"^(?:fecha|fechar|feche|sai|sair)(?: (?:isso|" + It + "))?" + End, Opt)] private static partial Regex Close();
    [GeneratedRegex(@"^(?:mostra|mostrar|coloca|poe|bota)(?: (?:pra mim|ai))? (?:os )?numeros?(?: na (?:tela|pagina))?" + End + "|^numera(?:r)?(?: " + It + "| tudo)?" + End, Opt)] private static partial Regex Numbers();
    [GeneratedRegex(@"^(?:(?:aumenta|aumentar|amplia|ampliar|maximiza|expande) " + It + "|(?:bota|coloca|poe|deixa) (?:em|na) tela (?:cheia|inteira)|tela cheia)" + End, Opt)] private static partial Regex Wide();
    [GeneratedRegex(@"^(?:(?:diminui|diminuir|encolhe|reduz|minimiza) " + It + "|sai da tela cheia)" + End, Opt)] private static partial Regex Narrow();
    [GeneratedRegex(@"^(?:clica|clicar|clique|aperta|apertar|aperte|pressiona|seleciona|selecionar)(?: (?:ai|aqui|pra mim))*(?: (?:n[ao]s?|em|[oa]s?))?(?: (?:botao|link|opcao|item|numero|aba|menu)(?: (?:d[aeo]s?|que diz|escrito|chamad[ao]))?)? (?<what>\S.*?)" + End + @"|^(?:abre|abrir|entra|entrar) (?:n?[ao] |em )?(?<link>link|botao|noticia|materia|video|resultado|receita|item|numero)(?: (?:d[aeo]s?|que (?:diz|fala)(?: d[aeo])?|sobre(?: [ao])?|chamad[ao]))? (?<what>\S.*?)" + End, Opt)] private static partial Regex Click();
    private static readonly string[] Order = ["primeir", "segund", "terceir", "quart", "quint"];
    [GeneratedRegex(@"^(?:clica|clicar|clique|abre|abrir|abra|entra|entrar|toca|bota|coloca|ve|assiste)(?: (?:n?[ao]|em))? (?<n>primeir[oa]|segund[oa]|terceir[oa]|quart[oa]|quint[oa])(?: (?:video|resultado|link|noticia|materia|opcao|item|receita|produto|site))?" + End, Opt)] private static partial Regex Nth();
    [GeneratedRegex(@"^(?:escreve|escrever|escreva|digita|digitar|digite|preenche|preencher)(?: (?:ai|aqui))? (?<what>\S.*?)(?: (?:no|em) (?:campo )?(?:d[aeo]s? )?(?<where>campo .+|nome|email|e-mail|telefone|endereco|cidade|cep|assunto|mensagem|comentario|busca|pesquisa))?$", Opt)] private static partial Regex Type();
    [GeneratedRegex(@"^(?:pesquisa|pesquisar|pesquise|procura|procurar|procure|busca|buscar|busque)(?: (?:ai|por))* (?<what>\S.*?) (?:aqui|ai|(?:n?ess[ae]|n?est[ae]|n[ao]) (?:site|pagina|janela)|nele|la)$|^(?:aqui|(?:ness[ae]|nest[ae]|n[ao]) (?:site|pagina|janela)),? (?:pesquisa|pesquise|procura|procure|busca|busque)(?: por)? (?<what>\S.*)$", Opt)] private static partial Regex Search();
    [GeneratedRegex(@"^(?:le|leia|ler)(?: (?:ai|pra mim|para mim|em voz alta))*(?: (?:isso|isto|tudo|" + It + @"))(?: (?:em voz alta|ai|aqui|pra mim|para mim))*$|^(?:le|leia) (?:pra|para) mim$|^o que (?:ta|esta|diz|tem)(?: escrito)? (?:ai|aqui|n?ess[ae] (?:pagina|noticia|materia|site)|n[ao] (?:pagina|noticia|materia|site))$", Opt)] private static partial Regex Read();
    [GeneratedRegex(@"^(?:me )?(?:resume|resumir|resuma|explica|explique|faz um resumo d[aeo])(?: (?:ai|pra mim|para mim))*(?: (?:isso|isto|" + It + @"))" + End + @"|^(?:do que|sobre o que|de que)(?: (?:se trata|fala|trata|e))? " + It + @"(?: (?:fala|trata|e))?$", Opt)] private static partial Regex Summarize();
    [GeneratedRegex(@"^(?:continua|continue|continuar|segue|pode continuar|mais)(?: lendo| a ler| a leitura)?" + End, Opt)] private static partial Regex More();
    [GeneratedRegex(@"^(?:numero |o |a |no |na )*(?<n>\d{1,2})$", Opt)] private static partial Regex Only();

    /// <param name="before">A conversa até antes desta fala.</param>
    public static QuickCommands.Quick? Match(string said, IReadOnlyList<AgentMessage> before, Func<string, bool> has)
    {
        if (!has(Tool)) return null;
        var (text, original) = Intents.Prepare(said);
        var last = before.LastOrDefault() is { Role: Roles.Assistant } m ? m.Content.TrimEnd() : "";
        if (last.EndsWith(AskClick, StringComparison.Ordinal))
        {
            if (Approval.IsNo(said)) return new("Tá bom, não cliquei.");
            if (Approval.IsYes(said) || text is "clica" or "clica mesmo" or "pode clicar") return Do(Confirm, new { });
        }
        if (last.EndsWith(AskMore, StringComparison.Ordinal))
        {
            if (Approval.IsNo(said)) return new("Tá bom.");
            if (Approval.IsYes(said) || More().IsMatch(text)) return Do(Reader, new { more = true });
        }
        if ((last.EndsWith(AskWhich, StringComparison.Ordinal) || last.EndsWith(AskNumber, StringComparison.Ordinal)) && Only().Match(Intents.Digits(text)) is { Success: true } n) return Act(PageActions.Click, n.Groups["n"].Value);
        if (Top().IsMatch(text)) return Act(PageActions.Top);
        if (Bottom().IsMatch(text)) return Act(PageActions.Bottom);
        if (Up().Match(text) is { Success: true } up && (up.Value.StartsWith("sobe") || up.Value.StartsWith("suba") || up.Value.StartsWith("subir") || up.Value.Contains("cima"))) return Act(PageActions.Up, up.Groups["bit"].Success ? "pouco" : "");
        if (Down().Match(text) is { Success: true } down) return Act(PageActions.Down, down.Groups["bit"].Success ? "pouco" : "");
        if (Back().IsMatch(text)) return Act(PageActions.Back);
        if (Forward().IsMatch(text)) return Act(PageActions.Forward);
        if (Reload().IsMatch(text)) return Act(PageActions.Reload);
        if (Wide().IsMatch(text)) return Act(PageActions.Wide);
        if (Narrow().IsMatch(text)) return Act(PageActions.Narrow);
        if (Close().IsMatch(text)) return Act(PageActions.Close);
        if (Numbers().IsMatch(text)) return Act(PageActions.Numbers);
        if (Read().IsMatch(text)) return Do(Reader, new { });
        if (Summarize().IsMatch(text)) return Do(Summary, new { }) with { Tell = true };
        if (Search().Match(text) is { Success: true } search) return Act(PageActions.Search, Cut(original, search.Groups["what"]));
        if (Nth().Match(text) is { Success: true } nth) return Act(PageActions.Click, "#" + (Array.FindIndex(Order, o => nth.Groups["n"].Value.StartsWith(o, StringComparison.Ordinal)) + 1));
        if (Click().Match(text) is { Success: true } click)
        {
            var what = Cut(original, click.Groups["what"]);
            return Only().Match(Intents.Digits(Intents.Fold(what))) is { Success: true } i ? Act(PageActions.Click, i.Groups["n"].Value) : Act(PageActions.Click, what, click.Groups["link"].Value is "" or "botao" ? "" : "link");
        }
        if (!Elsewhere().IsMatch(text) && Type().Match(text) is { Success: true } type) return Act(PageActions.Type, Cut(original, type.Groups["what"]), Regex.Replace(type.Groups["where"].Value, "^campo (?:d[aeo]s? )?", ""));
        return null;
    }

    /// <summary>Um pedido sobre a página aberta: vale sem dizer o nome dela.</summary>
    public static bool IsCommand(string said) => Match(said, [], _ => true) != null;

    // "Escreve um e-mail para o João" não é para o campo da página.
    [GeneratedRegex(@"^\w+ (?:(?:pra|para) mim )?(?:um|uma|o|a) (?:novo |nova )?(?:e-?mail|documento|texto|poema|carta|mensagem|post|resumo|redacao|relatorio|planilha|artigo|lista|bilhete|convite)\b|\b(?:na|numa|no|num) (?:minha |meu |lista|agenda|documento|calendario|linkedin)", Opt)] private static partial Regex Elsewhere();

    private static string Cut(string original, Group g) => original.Substring(g.Index, g.Length);
    private static QuickCommands.Quick Act(string action, string text = "", string field = "") => Do(Tool, new { action, text, field });
    private static QuickCommands.Quick Do(string tool, object args) => new(null, tool, JsonSerializer.Serialize(args, Readable)) { Quiet = true };
    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
