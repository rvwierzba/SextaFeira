using System.Text.Json;
using SextaFeira.Application.Agent.Pages;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// Operar a página aberta na janela dela. O que a página mostra não vai para a nuvem: clicar, rolar e ler são do código. Para resumir,
/// ela busca a mesma página de novo sem os logins da pessoa, e só essa versão pública vai para o modelo.
/// </summary>
public sealed class PageTools(IPageWindow window, IHttpClientFactory http) : IToolProvider
{
    private IReadOnlyList<ITool>? _tools;
    private (string Text, DateTime Utc)? _asked; // clique que espera a confirmação
    private (string Url, int Next) _reading;

    /// <summary>Sem página aberta, nada disto existe.</summary>
    public IReadOnlyList<ITool> GetTools() => window.IsOpen ? _tools ??= [.. Create()] : [];

    private IEnumerable<ITool> Create()
    {
        yield return new FunctionTool("page", PageTalk.Tool, "Opera a página que está aberta na janela, diante da pessoa: rolar, clicar, escrever num campo, pesquisar no site, voltar e fechar. Você não vê a página: use as palavras da pessoa.",
            """{"type":"object","properties":{"action":{"type":"string","enum":["descer","subir","topo","fim","voltar","avancar","recarregar","clicar","escrever","pesquisar","numerar","aumentar","diminuir","fechar"]},"text":{"type":"string","description":"o que clicar, escrever ou pesquisar"},"field":{"type":"string","description":"em que campo escrever"}},"required":["action"]}""",
            async (a, c, ct) => await DoAsync(new(a.Required("action"), a.Str("text") ?? "", a.Str("field") ?? ""), c, ct))
        { AnswersDirectly = true, Hidden = true, ForCapable = true, Refuses = c => window.Refuse(c.CompanionKey) };

        yield return new FunctionTool("page", PageTalk.Confirm, "Clica no que a pessoa confirmou.", FunctionTool.NoParams, async (_, c, ct) =>
        {
            if (_asked is not { } yes || DateTime.UtcNow - yes.Utc > TimeSpan.FromMinutes(2)) return "Passou um tempo. Me diz de novo onde clicar.";
            _asked = null;
            return await DoAsync(new(PageActions.Click, yes.Text, Sure: true), c, ct);
        }) { AnswersDirectly = true, Hidden = true, Refuses = c => window.Refuse(c.CompanionKey) };

        yield return new FunctionTool("page", PageTalk.Reader, "Lê em voz alta o texto da página.", FunctionTool.NoParams, async (a, c, ct) =>
        {
            var from = a.Str("more") != null ? _reading.Next : 0;
            var read = await window.DoAsync(c.CompanionKey, new(PageActions.Read, from.ToString()), ct);
            if (!read.Ok) return read.Text;
            if (from > 0 && read.Url != _reading.Url) read = await window.DoAsync(c.CompanionKey, new(PageActions.Read, "0"), ct); // mudou de página no meio
            _reading = (read.Url, read.Next);
            return read.Next > 0 ? $"{read.Text}\n{PageTalk.AskMore}" : read.Text;
        }) { AnswersDirectly = true, Hidden = true, ReturnsExternalContent = true, Harmless = true, Refuses = c => window.Refuse(c.CompanionKey) };

        yield return new FunctionTool("page", PageTalk.Summary, "Texto público da página aberta, para resumir.", FunctionTool.NoParams, async (_, c, ct) =>
        {
            var now = await window.DoAsync(c.CompanionKey, new(PageActions.Read, "0"), ct);
            if (now.Url.Length == 0 || PageRules.Address(now.Url) == null) return "Erro: a página não respondeu.";
            if (PageRules.Personal(now.Url)) return "Erro: esta página é particular, então o texto dela não vai para o modelo. Diga à pessoa que você pode ler em voz alta, se ela pedir: lê a página.";
            return await BuiltinTools.ReadWebpageAsync(http, now.Url, ct);
        }) { Hidden = true, ReturnsExternalContent = true, Harmless = true, Refuses = c => window.Refuse(c.CompanionKey) };
    }

    private async Task<string> DoAsync(PageOrder order, ToolContext c, CancellationToken ct)
    {
        if (order.Action is PageActions.Open or PageActions.Read) return "Isso eu não faço por aqui.";
        if (order.Action is PageActions.Click or PageActions.Type or PageActions.Search && order.Text.Trim().Length == 0) return order.Action == PageActions.Click ? "Clicar em quê?" : "Escrever o quê?";
        var done = await window.DoAsync(c.CompanionKey, order, ct);
        if (done.Ask != null)
        {
            _asked = (order.Text, DateTime.UtcNow);
            return $"Esse botão pode comprar, enviar ou apagar alguma coisa. {PageTalk.AskClick}"; // o nome do botão é texto da página: não entra na conversa
        }
        if (!done.Ok) return done.Text;
        return order.Action switch
        {
            PageActions.Click => "Cliquei.", PageActions.Type => "Escrevi.", PageActions.Search => $"Pesquisando {order.Text}.", PageActions.Numbers => $"Pronto. {PageTalk.AskNumber}", PageActions.Close => "Fechei a página.",
            _ => PageTalk.Done,
        };
    }
}
