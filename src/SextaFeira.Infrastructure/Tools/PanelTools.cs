using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// O painel de automações por voz, na web e no aplicativo. Quem conta é o código: vagas e rascunhos não vão para o modelo.
/// Enviar um e-mail ou publicar um post sempre mostra o texto e espera o "sim".
/// </summary>
public sealed partial class PanelTools(AutomationPanel panel, LinkedInPoster linkedin) : IToolProvider
{
    private const int Listed = 5, Told = 700;
    private static readonly string[] Topics = ["vaga", "emprego", "candidat", "postage", "imove", "casas", "painel", "automac"];
    private static readonly string[] Shown = ["pendentes", "Primeir", "Segund", "Terceir", "Quart", "Quint"];

    /// <summary>Como falar de cada seção. Uma que o painel criar depois usa o próprio nome.</summary>
    private sealed record Kind(string One, string Many, bool Female, string[] Titles, string[] Text, string[] Links, string[] States);
    private static readonly Dictionary<string, Kind> Kinds = new()
    {
        ["vagas"] = new("vaga", "vagas", true, ["titulo", "empresa"], ["resumo", "mensagem_pronta"], ["link"], ["enviado", "concluido", "descartado", "pendente"]),
        ["posts"] = new("post", "posts", false, ["tema"], ["texto_post"], ["imagem_url"], ["postado", "descartado", "pendente"]),
        ["casas"] = new("casa", "casas", true, ["titulo", "bairro", "preco"], ["descricao"], ["link"], ["visitado", "descartado", "pendente"]),
        ["logs"] = new("aviso de erro", "avisos de erro", false, ["automacao", "origem", "titulo", "erro"], ["mensagem", "detalhes", "erro"], ["link"], ["resolvido", "pendente"]),
    };
    private static Kind Of(string section) => Kinds.GetValueOrDefault(section) ?? new($"item de {section}", $"itens de {section}", false, ["titulo", "nome", "tema"], ["resumo", "descricao", "texto", "mensagem"], ["link", "url"], ["concluido", "descartado", "pendente"]);

    // O que ela acabou de contar: "a segunda" é a desta lista, mesmo que o painel mude nesse meio tempo.
    private readonly Dictionary<string, List<JsonElement>> _shown = [];
    private string _section = "vagas";
    private (string Section, JsonElement Item)? _last, _asked;

    private IReadOnlyList<ITool>? _tools;
    public IReadOnlyList<ITool> GetTools() => panel.Where != null ? _tools ??= [.. Create()] : [];

    private IEnumerable<ITool> Create()
    {
        yield return Tool("itens", "Conta o que está pendente no painel de automações do usuário: vagas de emprego, posts para o LinkedIn e casas para alugar.",
            """{"type":"object","properties":{"secao":{"type":"string","enum":["vagas","posts","casas","logs",""],"description":"vazio para um resumo de tudo"}}}""", (a, _, ct) => ItemsAsync(a.Str("secao") ?? "", ct), harmless: true);
        yield return new ItemTool(this);
        yield return Tool("sobre", "Explica como funcionam as automações do usuário: o que cada uma busca, quando roda e com quais critérios.",
            """{"type":"object","properties":{"assunto":{"type":"string","description":"vagas, posts, casas; vazio para todas"}}}""", (a, _, ct) => AboutAsync(a.Str("assunto") ?? "", ct), harmless: true);
        yield return Tool("abrir", "Abre na tela o site do painel de automações.", FunctionTool.NoParams, (_, c, _) => { c.Show?.Invoke(panel.Where!.Page, "Painel de automações"); return Task.FromResult("Abrindo o painel."); });
    }

    private static FunctionTool Tool(string name, string description, string schema, Func<JsonElement, ToolContext, CancellationToken, Task<string>> run, bool harmless = false) =>
        new("panel", $"{PanelTalk.Source}__{name}", description, schema, async (a, c, ct) => { try { return await run(a, c, ct); } catch (AutomationPanel.PanelException ex) { return ex.Message; } })
        { AnswersDirectly = true, ReturnsExternalContent = true, Harmless = harmless, Topics = Topics };

    private sealed class ItemTool(PanelTools owner) : ITool
    {
        public ToolSpec Spec { get; } = new($"{PanelTalk.Source}__item", "Age sobre um item do painel de automações do usuário: conta os detalhes, abre o link, muda a situação, envia o e-mail da vaga ou publica o post.",
            JsonDocument.Parse("""{"type":"object","properties":{"secao":{"type":"string","enum":["vagas","posts","casas","logs"]},"qual":{"type":"string","description":"posição na lista (1, 2...) ou parte do nome"},"acao":{"type":"string","enum":["contar","abrir","enviar","publicar","concluir","descartar","enviado","postado","visitado","resolvido","pendente"]}},"required":["acao"]}""").RootElement.Clone());
        public string Source => "panel";
        public IReadOnlyList<string> Topics => PanelTools.Topics;
        public bool AnswersDirectly => true;
        public bool ReturnsExternalContent => true;

        public string? Refuse(JsonElement a, ToolContext c)
        {
            if (!Outgoing(a)) return null;
            if (owner.Find(a) is not { } found) return "Não sei de qual você está falando. Me pergunta antes o que está pendente, e aí me diz o número.";
            return a.Str("acao") == "publicar" ? found.Section != "posts" ? "Só dá para publicar os posts." : Text(found.Item, "texto_post").Length is 0 or > LinkedInPoster.MaxText ? "Este post está vazio ou passa do limite do LinkedIn." : null
                : found.Section != "vagas" ? "Só as vagas têm e-mail para enviar."
                : found.Item.TryGetProperty("draft_missing", out _) ? "O rascunho desta vaga não está mais no Gmail." : Text(found.Item, "draft_body_plain").Length == 0 ? "Esta vaga não tem um e-mail pronto. Se quiser, eu abro o link dela." : null;
        }

        public ApprovalRequest? RequiresApproval(JsonElement a)
        {
            if (!Outgoing(a)) return null;
            owner._asked = owner.Find(a); // sai exatamente o que for mostrado
            var item = owner._asked?.Item ?? default;
            return a.Str("acao") == "publicar" ? new("publicar no seu LinkedIn", [new("texto", Text(item, "texto_post"))])
                : new($"enviar o e-mail da vaga {owner.Name("vagas", item)}", [new("para", Text(item, "draft_to")), new("assunto", Text(item, "draft_subject")), new("anexos", Attached(item)), new("texto", Text(item, "draft_body_plain"))]);
        }

        public async Task<string> InvokeAsync(JsonElement a, ToolContext c, CancellationToken ct)
        {
            try { return await owner.ActAsync(a, c, ct); }
            catch (AutomationPanel.PanelException ex) { return ex.Message; }
        }

        private static bool Outgoing(JsonElement a) => a.Str("acao") is "enviar" or "publicar";
        private static string Attached(JsonElement item) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("draft_attachments", out var l) && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() > 0 ? string.Join(", ", l.EnumerateArray()) : "nenhum";
    }

    private async Task<string> ItemsAsync(string section, CancellationToken ct)
    {
        var data = await panel.ItemsAsync(ct);
        section = Section(section, data.Keys);
        if (section.Length == 0)
        {
            foreach (var (key, list) in data) _shown[key] = list;
            var some = data.Where(d => d.Value.Count > 0).Select(d => $"{d.Value.Count} {(d.Value.Count == 1 ? Of(d.Key).One : Of(d.Key).Many)}").ToList();
            return some.Count == 0 ? "O painel está em dia: nada pendente." : $"No painel tem {Join(some)} esperando você. Quer ouvir quais?";
        }
        if (!data.TryGetValue(section, out var items)) return $"O painel não tem uma parte chamada {section}.";
        (_section, _last) = (section, items.Count == 1 ? (section, items[0]) : null);
        _shown[section] = items;
        var kind = Of(section);
        if (items.Count == 0) return kind.Female ? $"Nenhuma {kind.One} pendente no painel." : $"Nenhum {kind.One} pendente no painel.";
        if (items.Count == 1) return $"Tem {(kind.Female ? "uma" : "um")} {kind.One}: {Name(section, items[0])}. Quer que eu conte mais?";
        return $"Tem {items.Count} {kind.Many}. {string.Join(' ', items.Take(Listed).Select((item, i) => $"{Shown[i + 1]}{(kind.Female ? "a" : "o")}, {Name(section, item)}."))}{(items.Count > Listed ? " E tem mais no painel." : "")} Quer saber mais de {(kind.Female ? "alguma" : "algum")}?";
    }

    private async Task<string> ActAsync(JsonElement a, ToolContext c, CancellationToken ct)
    {
        var act = a.Str("acao") ?? "contar";
        if (act is "enviar" or "publicar")
        {
            if (_asked is not { } yes) return "Não achei mais este item. Me pergunta de novo o que está pendente.";
            _asked = null;
            if (act == "enviar")
            {
                await panel.ActAsync("send_draft", yes.Section, Text(yes.Item, "id"), null, ct);
                return $"Enviei o e-mail da vaga {Name(yes.Section, yes.Item)}.";
            }
            var text = Text(yes.Item, "texto_post");
            if (await linkedin.PostAsync(text, ct) is not { } said)
            {
                _last = yes;
                c.Show?.Invoke(LinkedInPoster.ShareUrl(text), "Post no LinkedIn");
                return "Abri o LinkedIn com o texto pronto. Depois de publicar, me diz: já postei.";
            }
            if (said.StartsWith("Erro", StringComparison.Ordinal)) return said;
            await panel.ActAsync("update_status", yes.Section, Text(yes.Item, "id"), "postado", ct);
            return $"{said} E já marquei como postado no painel.{(Text(yes.Item, "imagem_url").Length > 0 ? " A imagem não foi junto: se quiser, coloca pelo LinkedIn." : "")}";
        }

        if (_shown.Count == 0) foreach (var (key, list) in await panel.ItemsAsync(ct)) _shown[key] = list;
        if (Find(a) is not { } found) return "Não achei esse no painel. Me pergunta o que está pendente, e aí me diz o número.";
        _last = found;
        _section = found.Section;
        var (section, item) = found;
        var (kind, name) = (Of(section), Name(section, item));
        if (act == "abrir")
        {
            if (kind.Links.Select(l => Text(item, l)).FirstOrDefault(l => Uri.TryCreate(l, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps) is not { } link) return $"{(kind.Female ? "Essa" : "Esse")} não tem um link que eu possa abrir.";
            c.Show?.Invoke(link, name);
            return $"Abrindo {name}.";
        }
        if (act == "contar") return Detail(section, item);
        if (PanelTalk.Status(act, kind.States.Concat(await StatesAsync(section, ct))) is not { } status) return "Não conheço essa situação no painel.";
        await panel.ActAsync("update_status", section, Text(item, "id"), status, ct);
        return $"Pronto, marquei como {(kind.Female && status.EndsWith('o') ? status[..^1] + "a" : status).Replace("concluid", "concluíd")}: {name}.{(status == "descartado" ? " Se foi engano, diz: volta para pendente." : "")}";
    }

    private string Detail(string section, JsonElement item)
    {
        var kind = Of(section);
        var text = kind.Text.Select(t => Text(item, t)).FirstOrDefault(t => t.Length > 0) ?? "";
        var mail = section == "vagas" && Text(item, "draft_body_plain").Length > 0 ? $" Tem um e-mail pronto para {Text(item, "draft_to")}. Se quiser que eu mande, diz: envia o e-mail." : "";
        return $"{Name(section, item)}. {Short(text)}{mail}".Trim();
    }

    // ── Achar de qual a pessoa está falando ──────────────────

    private (string Section, JsonElement Item)? Find(JsonElement a)
    {
        var (section, which) = (Section(a.Str("secao") ?? "", _shown.Keys), (a.Str("qual") ?? "").Trim());
        if (which.Length == 0) return _last is { } last && (section.Length == 0 || last.Section == section) ? last : _shown.GetValueOrDefault(section) is [var only] ? (section, only) : null;
        var lists = section.Length > 0 ? [section] : _shown.Keys.OrderBy(k => k != _section).ToArray();
        if (PanelTalk.Position(which, _shown.GetValueOrDefault(lists.FirstOrDefault() ?? "")?.Count ?? 0) is { } at)
            return _shown.GetValueOrDefault(lists.FirstOrDefault() ?? "") is { } list && at >= 0 && at < list.Count ? (lists[0], list[at]) : null;
        var words = WakeWord.Normalize(which).Split(' ').Where(w => w.Length > 2).ToList();
        if (words.Count == 0) return null;
        var scored = lists.SelectMany(s => (_shown.GetValueOrDefault(s) ?? []).Select(i => (Section: s, Item: i, Score: words.Count(WakeWord.Normalize(Name(s, i)).Split(' ').Contains)))).Where(s => s.Score > 0).OrderByDescending(s => s.Score).ToList();
        return scored.Count == 0 || scored.Count > 1 && scored[0].Score == scored[1].Score ? null : (scored[0].Section, scored[0].Item); // na dúvida, não escolhe
    }

    private static string Section(string said, IEnumerable<string> known)
    {
        var name = WakeWord.Normalize(said);
        return name.Length == 0 ? "" : known.FirstOrDefault(k => WakeWord.Normalize(k) is var n && (n == name || n.TrimEnd('s') == name.TrimEnd('s'))) ?? name;
    }

    private string Name(string section, JsonElement item)
    {
        var parts = Of(section).Titles.Select(t => Short(Text(item, t), 120)).Where(t => t.Length > 0).Distinct().ToList();
        if (parts.Count == 0) return "sem título";
        return section == "vagas" && parts.Count > 1 ? $"{parts[0]}, na {parts[1]}" : string.Join(", ", parts);
    }

    private static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString().Trim() : "";
    private static string Join(List<string> l) => l.Count < 2 ? string.Concat(l) : $"{string.Join(", ", l[..^1])} e {l[^1]}";

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    private static string Short(string text, int max = Told)
    {
        text = Spaces().Replace(text, " ").Trim();
        if (text.Length <= max) return text;
        var end = text.LastIndexOfAny(['.', '!', '?'], max);
        return end > max / 3 ? text[..(end + 1)] : text[..text.LastIndexOf(' ', max)] + "...";
    }

    // ── O que o próprio painel explica ───────────────────────

    [GeneratedRegex(@"^###\s+(?:\d+\.\s*)?(?<title>.+?)\s*\n(?<body>.*?)(?=^#{1,3}\s|\z)", RegexOptions.Multiline | RegexOptions.Singleline)] private static partial Regex Blocks();
    [GeneratedRegex(@"\[(?<t>[^\]]*)\]\([^)]*\)|https?://\S+|[*`#>]|^\s*-\s+", RegexOptions.Multiline)] private static partial Regex Marks();
    [GeneratedRegex(@"`(?<tab>\w+)`[^\n]*?`status`\s*\((?<all>[^)]*)\)")] private static partial Regex Tabs();

    internal static IReadOnlyList<(string Title, string Body)> Automations(string guide)
    {
        guide = guide.Replace("\r", "");
        var start = Regex.Match(guide, @"^##\s+.*automa[cç][oõ]es.*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var part = start.Success ? guide[(start.Index + start.Length)..] : guide;
        var end = Regex.Match(part, @"^##\s", RegexOptions.Multiline);
        return Blocks().Matches(end.Success ? part[..end.Index] : part).Select(m => (m.Groups["title"].Value, Marks().Replace(m.Groups["body"].Value, "${t}").Trim())).ToList();
    }

    private async Task<string> AboutAsync(string subject, CancellationToken ct)
    {
        if (await panel.GuideAsync(ct) is not { } guide || Automations(guide) is not { Count: > 0 } all) return "Não achei a explicação das automações no repositório do painel.";
        var word = WakeWord.Normalize(subject).TrimEnd('s');
        var one = word.Length > 2 ? all.FirstOrDefault(b => WakeWord.Normalize(b.Title).Contains(word)) : default;
        if (one.Title != null) return $"{one.Title}. {Short(string.Join(' ', one.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('.', ' ') + ".")))}";
        return $"São {all.Count} automações: {Join(all.Select(b => b.Title).ToList())}. Quer que eu explique alguma?";
    }

    /// <summary>As situações que o repositório do painel lista para a seção, para acompanhar mudanças feitas lá.</summary>
    private async Task<IEnumerable<string>> StatesAsync(string section, CancellationToken ct)
    {
        if (await panel.GuideAsync(ct) is not { } guide) return [];
        return Tabs().Matches(guide).Where(m => m.Groups["tab"].Value.StartsWith(section, StringComparison.OrdinalIgnoreCase)).SelectMany(m => m.Groups["all"].Value.Split(',')).Select(s => s.Trim(' ', '`')).Where(s => s.Length is > 2 and < 30 && s != "historico").Distinct();
    }
}
