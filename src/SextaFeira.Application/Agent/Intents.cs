using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// Entende por código os pedidos do dia a dia, ditos de várias formas, e escolhe a ferramenta e os dados. O modelo local é
/// pequeno: ele erra na escolha e às vezes responde sem consultar nada. Aqui ele só conta o resultado, quando precisa.
/// Na dúvida devolve null, e o pedido segue o caminho normal.
/// </summary>
public static partial class Intents
{
    public const string AskHour = "A que horas?";
    public const string OnlyReads = "Por enquanto só consigo ler seus e-mails, não enviar.";

    private const RegexOptions Opt = RegexOptions.CultureInvariant;
    private const string Mail = @"e-?mails?";
    private const string Day = @"(?:depois de amanha|amanha|hoje|(?:n[ao] |ness[ae] |nest[ae] )?(?:proxim[ao] )?(?:segunda|terca|quarta|quinta|sexta)(?:-feira| feira)?|(?:n[ao] |ness[ae] |nest[ae] )?(?:proximo )?(?:sabado|domingo))(?: que vem)?";

    [GeneratedRegex(@"^(?:(?:ei|oi|ola)[, ]+)?(?:sexta(?:[- ]feira)?[,.!: ]+)?(?:por favor[, ]+)?(?:(?:voce )?(?:pode|consegue|poderia) )?", Opt)] private static partial Regex Lead();
    [GeneratedRegex(@"(?:[, ]+(?:por favor|por gentileza|ta|ta bom|valeu|obrigad[oa]))?[\s.!?…]*$", Opt)] private static partial Regex Tail();
    // Dois pedidos na mesma frase: melhor o modelo ver tudo do que o código atender metade.
    [GeneratedRegex(@"\be (?:me|depois|tambem|ai|coloca|bota|poe|tira|lembra|manda|responde|conta|fala|diz|pesquisa|procura|toca|abre|ve|qual|quanto|quem|como|que horas)\b|[.!?] ", Opt)] private static partial Regex TwoRequests();

    [GeneratedRegex(@"^(?:adiciona|adicionar|acrescenta|acrescentar|inclui|incluir|coloca|colocar|coloque|bota|botar|poe|por|anota|anotar) (?:ai )?(?<items>.+?) (?:na|a) (?:minha )?lista (?:de |do |da )?(?<list>\w+)$", Opt)] private static partial Regex ListAdd();
    [GeneratedRegex(@"^(?:adiciona|acrescenta|inclui|coloca|coloque|bota|poe|anota) (?:ai )?na (?:minha )?lista (?:de |do |da )(?<list>\w+)[:,]? (?<items>.+)$", Opt)] private static partial Regex ListAddAfter();
    [GeneratedRegex(@"^(?:esvazia|esvaziar|esvazie|limpa|limpar|limpe|zera|zerar|apaga|apagar) (?:tod[oa] )?(?:a )?(?:minha )?lista (?:de |do |da )?(?<list>\w+)(?: (?:toda|inteira))?$", Opt)] private static partial Regex ListClear();
    [GeneratedRegex(@"^(?:conecta|conectar|conecte|liga|loga|logar|faz(?:er)? login|quero conectar) (?:ai )?(?:com )?(?:o |a |no |na |ao |em )?(?:meu |minha )?(?:conta (?:do|da|no|na) )?(?<service>(?:google )?(?:gmail|e-?mail|agenda|calendario|drive|docs|notion|git ?hub|spotify|linked ?in)|google)$", Opt)] private static partial Regex Connect();
    [GeneratedRegex(@"^(?:tira|tirar|tire|remove|remover|risca|apaga|exclui) (?:o |a |os |as )?(?<items>.+?) da (?:minha )?lista (?:de |do |da )?(?<list>\w+)$", Opt)] private static partial Regex ListRemove();

    [GeneratedRegex(@"^(?:me lembr[ae](?:r)?|me avis[ae](?:r)?|(?:cria|coloca|bota|poe|faz|marca) (?:um )?lembrete)\b(?<rest>.*)$", Opt)] private static partial Regex Remind();
    [GeneratedRegex(@"\b(?:tod[oa]s?|cada|sempre|diariamente|semanalmente|antes|depois d[aeo]s?|quando|se)\b", Opt)] private static partial Regex TooHard();
    [GeneratedRegex(@"\b" + Day + @"\b", Opt)] private static partial Regex DayWord();
    [GeneratedRegex(@"\b(?:(?:(?:la )?pel[ao]s?|as|a|ate as) )?(?:(?<noon>(?:ao )?meio[- ]dia)|(?<mid>(?:a )?meia[- ]noite)|(?<=\b(?:as|a|pelas|ate as) )(?<h>\d{1,2})(?:(?::|h| e )(?<m>\d{1,2}))?(?: ?h\b| horas?)?(?<half> e meia)?)(?: (?:em ponto|(?:da|de) (?<part>manha|tarde|noite|madrugada)))?(?![\w%]|:\d)", Opt)] private static partial Regex Clock();
    [GeneratedRegex(@"\b(?:daqui a|daqui|em) (?<t>(?:\w+ )?(?:meia hora|\w+ (?:horas?|minutos?))(?: e (?:meia|\w+ minutos?))?)", Opt)] private static partial Regex FromNow();
    [GeneratedRegex(@"^[\s,:]*(?:(?:de|que|pra|para|pro|do|da) )?|[\s,:]+(?:de|que|pra|para|as|a|na|no)?\s*$", Opt)] private static partial Regex Edges();

    [GeneratedRegex(@"^(?:lembr[ae]|lembre-se|guard[ae]|anot[ae]|grav[ae]|memoriz[ae]|nao (?:se )?esquec[ae]|fica sabendo|sab[ei]a?)(?: ai| isso| bem)?[:,]?(?: na (?:sua )?memoria)?[:,]? (?:de )?que (?!dias?\b|horas?\b|voce\b|e\b|tem\b|foi\b)(?<fact>.{4,200})$", Opt)] private static partial Regex Remember();

    [GeneratedRegex(@"^(?:(?:para|cancela|cancele|desliga|apaga|tira) )(?:o |esse |este |meu |aquele )?(?:timer|cronometro|lembrete|alarme)$", Opt)] private static partial Regex CancelOne();

    [GeneratedRegex(@"^(?:(?:ve|olha|checa|confere|verifica) (?:ai )?se )?(?:eu )?(?:tem|chegou|tenho|recebi|ha|chegaram) (?:algum |alguns |uns |um )?" + Mail + @"(?: novos?| nao lidos?| pra mim| para mim)*(?<today> hoje)?$|^(?:le|leia|ler|ve|ver|mostra|olha|olhar|checa|checar|confere|verifica|resume|resumir) (?:pra mim |para mim |ai )?(?:os |meus |os meus |as |minhas )*(?:ultimos )?" + Mail + @"(?: novos?| nao lidos?)*(?<today> de hoje| hoje)?$", Opt)] private static partial Regex MailNew();
    [GeneratedRegex(@"^(?:(?:ve|olha|checa|confere|verifica) (?:ai )?se )?(?:(?:chegou|tem|recebi|veio|tenho|ha) (?:algum |alguma |um |uma )?(?:" + Mail + @"|coisa|mensagem)(?: novos?| nova)? (?:do|da|de|dos|das) (?<who>[\w][\w .-]{1,40}?)|(?:o |a |os |as )?(?<who>[\w][\w .-]{1,40}?) me (?:mandou|enviou|escreveu|respondeu)(?: (?:alguma coisa|algo|algum " + Mail + @"|um " + Mail + @"|" + Mail + @"|alguma mensagem))?(?: por " + Mail + @")?)(?<today> hoje)?$", Opt)] private static partial Regex MailFrom();
    [GeneratedRegex(@"^(?:le|leia|ler|abre|abrir|mostra|resume|resumir|o que diz|o que fala)(?: ai)?(?: pra mim| para mim)? (?:o |a )?(?:ultimo |ultima )?(?:" + Mail + @"|mensagem) (?:do|da|de|dos|das) (?<who>[\w][\w .-]{1,40}?)(?: (?:sobre|a respeito d[aeo]|falando d[aeo]) (?:o |a |os |as )?(?<about>[\w ]{2,60}))?(?: pra mim| para mim)?$", Opt)] private static partial Regex MailRead();
    [GeneratedRegex(@"^(?:manda|mandar|mande|envia|enviar|envie|escreve|escrever|responde|responder|responda|encaminha|encaminhar)\b.*(?:\b" + Mail + @"\b|\bdizendo\b)", Opt)] private static partial Regex MailSend();
    [GeneratedRegex(@"^(?:mim|hoje|ontem|trabalho|cobranca|promocao|gente|alguem|quem|ele|ela|eles|elas|voce|que|ninguem)$", Opt)] private static partial Regex NotAName();

    [GeneratedRegex(@"^(?:e )?(?:(?:sera que )?(?:vai|ta) (?:chover|chovendo|fazer (?:sol|frio|calor)|esfriar|esquentar)|(?:como|que tal) (?:e que )?(?:ta|esta|vai estar|vai ficar|fica|anda|e) o (?:tempo|clima)|qual (?:e )?a (?:previsao(?: do tempo)?|temperatura)|(?:a )?previsao do tempo|(?:me (?:diz|fala) )?(?:o |a )?(?:clima|temperatura)|quantos graus (?:ta|esta|tem|faz|vai fazer)|(?:ta|esta) (?:muito )?(?:frio|calor|quente))(?<rest>(?: .*)?)$", Opt)] private static partial Regex Weather();
    [GeneratedRegex(@"^(?:(?:e )?(?:voce )?sabe (?:me dizer )?)?(?:(?:onde|aonde|em que (?:cidade|lugar)) (?:e que )?(?:eu )?(?:to|tou|estou)(?: eu)?|qual (?:e )?(?:a )?minha (?:localizacao|cidade))(?: (?:agora|atual|exata))*$", Opt)] private static partial Regex WhereAmI();
    // Também no fim da fala: "você está enganado. Eu estou numa cidade chamada Itajaí."
    [GeneratedRegex(@"\b(?:(?:estou|to|tou|moro) (?:numa|em uma|na) cidade (?:chamada|de)|(?:a )?minha cidade (?:e|se chama)|moro em) (?!um\b|uma\b|casa\b|apartamento\b)(?<city>[a-z][a-z' -]{2,40})$", Opt)] private static partial Regex MyCity();
    [GeneratedRegex(@"^(?: (?:agora|ai|la fora|" + Day + @"|de (?:manha|tarde|noite)|(?:em|no|na|pra|para|de) (?<city>(?!casa\b|semana\b)[a-z][a-z' -]{2,40}?)))*$", Opt)] private static partial Regex WeatherRest();

    [GeneratedRegex(@"^(?:entao )?(?:me )?(?:conta|fala|diz|da|manda|quero|sabe) (?:pra mim |me |ai )*(?:uma|alguma|outra) curiosidade(?: (?:sobre|de|do|da) (?<topic>\w.*?))?$", Opt)] private static partial Regex Trivia();
    [GeneratedRegex(@"^(?:quem (?:foi|e|era|escreveu|inventou|descobriu|criou|pintou|compos|dirigiu|ganhou|venceu|fundou)|quando (?:foi|nasceu|morreu|comecou|terminou|acabou)|em que (?:ano|cidade|pais)|onde (?:fica|nasceu|morreu)) \w.*$", Opt)] private static partial Regex Fact();
    [GeneratedRegex(@"\b(?:voce|vc|eu|me|mim|meu|minha|meus|minhas|nosso|nossa|isso|isto|esse|essa|este|esta|ele|ela|eles|elas|aqui|ai)\b", Opt)] private static partial Regex Pronoun();

    private const string N = @"(?:r\$ ?)?(?<{0}>\d+(?:\.\d{{3}})*(?:,\d+)?)(?: ?(?:reais|real))?";
    private static readonly Regex Asks = new(@"\b(?:quanto|calcula|calcular|calcule|qual (?:e )?o valor|conta)\b", Opt);
    private static readonly Regex PercentOf = new(F("a") + @" ?(?:%|por cento) (?:de|do|da|sobre) (?:um \w+ de )?" + F("b") + @"(?![\d,])", Opt);
    private static readonly Regex PercentChange = new(F("b") + @",? (?:com|menos|mais)(?: (?:um|uma))?(?: (?<k>desconto|acrescimo|aumento|juros) de)? " + F("a") + @" ?(?:%|por cento)(?: de (?<k>desconto|acrescimo|aumento|juros))?", Opt);
    private static readonly Regex Simple = new(@"^(?:quanto (?:e|da|fica|sao)|calcula|calcule)(?: (?:a conta|ai))?:? " + F("a") + @" (?<op>mais|menos|vezes|x|dividido por|dividido para|sobre|\+|-|\*|/) " + F("b") + "$", Opt);
    private static string F(string name) => string.Format(CultureInfo.InvariantCulture, N, name);

    private const string Change = @"(?:a |o )?(?:ultima |ultimo )?(?:mudanca|alteracao|pedido)", OfCode = @" (?:n|d)o (?:seu |teu |meu )?codigo";
    [GeneratedRegex(@"^(?:no|(?:muda|mude|mudar|mexe|mexer|altera|alterar|melhora|melhorar|arruma|arrumar|corrige|corrigir|conserta)(?: no| o)?) (?:seu|teu) (?:proprio )?codigo(?: fonte)?,?(?: e| pra| para)? (?!(?:tem|existe|usa|qual|quais|como|o que|quant\w+|onde|quando|por que)\b).{6,}$", Opt)] private static partial Regex CodeAsk();
    [GeneratedRegex(@"^(?:(?:e )?como (?:esta|ta|anda|vai|ficou)|(?:ja )?(?:terminou|acabou)|ficou pront[ao]) " + Change + OfCode + "$", Opt)] private static partial Regex CodeHow();
    [GeneratedRegex(@"^(?:pode )?(?:publica|publique|publicar|salva|salve|salvar) " + Change + "(?:" + OfCode + ")?$", Opt)] private static partial Regex CodeSave();
    [GeneratedRegex(@"^(?:pode )?(?:desfaz|desfaca|desfazer|descarta|descartar) " + Change + OfCode + "$", Opt)] private static partial Regex CodeUndo();

    public static QuickCommands.Quick? Match(string said, DateTime now, Func<string, bool> has)
    {
        var (text, original) = Prepare(said);
        if (has("set_place") && MyCity().Match(text) is { Success: true } my) return Tool("set_place", new { city = Slice(original, my.Groups["city"]) });
        if (text.Length is < 4 or > 240) return null;
        (text, original) = Plainly(text, original);

        // Antes do teste de dois pedidos: o que ela não faz, não faz de nenhum jeito.
        if (has("gmail__search_threads") && !has("gmail__send_message") && MailSend().IsMatch(text)) return new(OnlyReads);
        if (Whole(text, original, has) is { } whole) return whole;
        // Um pedido de código pode ter vários verbos: vai inteiro. Vale mesmo sem o aprendizado carregado, como no celular.
        if (has("code_task") && CodeAsk().IsMatch(text)) return Tool("code_task", new { request = original });
        if (has("code_status") && CodeHow().IsMatch(text)) return Tool("code_status", new { });
        if (has("code_save") && CodeSave().IsMatch(text)) return Tool("code_save", new { });
        if (has("code_undo") && CodeUndo().IsMatch(text)) return Tool("code_undo", new { });
        if (has("open_on_computer") && Inside(text, original) is { } inside) return inside;
        if (TwoRequests().IsMatch(text)) return null;

        if (has("manage_list"))
        {
            var add = ListAdd().Match(text) is { Success: true } a ? a : ListAddAfter().Match(text);
            if (add.Success) return List("add", add, original);
            if (ListClear().Match(text) is { Success: true } c) return Tool("manage_list", new { action = "clear", list = Slice(original, c.Groups["list"]).ToLowerInvariant() });
            if (ListRemove().Match(text) is { Success: true } r) return List("remove", r, original);
        }
        if (has("cancel_reminder") && CancelOne().IsMatch(text)) return Tool("cancel_reminder", new { id = "" });
        if (has("set_reminder") && Remind().Match(text) is { Success: true } remind) return Reminder(text, original, remind.Groups["rest"], now);
        // Com dia ou hora, "lembra que..." pode ser um lembrete: o modelo decide.
        if (has("remember") && Remember().Match(text) is { Success: true } mem && !DayWord().IsMatch(text) && !Clock().IsMatch(Digits(text)))
            return Tool("remember", new { fact = Capital(Slice(original, mem.Groups["fact"])) });

        if (has("gmail__search_threads"))
        {
            if (MailNew().Match(text) is { Success: true } fresh)
                return Tool("gmail__search_threads", new { query = "in:inbox is:unread" + (fresh.Groups["today"].Success ? " newer_than:1d" : "") }, tell: true) with { Empty = "Nenhum e-mail novo." };
            var read = MailRead().Match(text);
            var from = read.Success ? read : MailFrom().Match(text);
            if (from.Success && !NotAName().IsMatch(from.Groups["who"].Value))
            {
                var who = Slice(original, from.Groups["who"]).Trim();
                var query = $"from:{(who.Contains(' ') ? $"({who})" : who)}{(from.Groups["today"].Success ? " newer_than:1d" : "")}";
                return Tool("gmail__search_threads", new { query }, tell: true) with { Empty = $"Não achei e-mail de {who}.", Open = read.Success ? "gmail__get_thread" : null, About = read.Groups["about"].Value };
            }
        }

        // Depois do e-mail: "abre o e-mail da Marina" é ler, não abrir um site.
        if (OnComputer(text, original, has) is { } onComputer) return onComputer;

        if (has("where_am_i") && WhereAmI().IsMatch(text)) return Tool("where_am_i", new { });
        if (has("get_weather") && Weather().Match(text) is { Success: true } w && WeatherRest().Match(w.Groups["rest"].Value) is { Success: true } where)
        {
            if (!where.Groups["city"].Success) return Tool("get_weather", new { }, tell: true) with { Say = r => WeatherTalk.Say(r, said) };
            var city = where.Groups["city"];
            return Tool("get_weather", new { city = original.Substring(w.Groups["rest"].Index + city.Index, city.Length) }, tell: true) with { Say = r => WeatherTalk.Say(r, said) };
        }

        if (has("calculate") && Sum(Digits(text)) is { } expression) return Tool("calculate", new { expression });
        // De cabeça, o modelo pequeno inventa a curiosidade.
        if (has("connect_service") && Connect().Match(text) is { Success: true } link)
            return Tool("connect_service", new { service = Slice(original, link.Groups["service"]) });
        if (has("web_search") && Trivia().Match(text) is { Success: true } trivia)
            return Tool("web_search", new { query = "curiosidade " + (trivia.Groups["topic"].Success ? "sobre " + Slice(original, trivia.Groups["topic"]) : Topics[(now.DayOfYear + now.Hour + now.Minute) % Topics.Length]) }, tell: true);
        if (has("web_search") && Fact().IsMatch(text) && !Pronoun().IsMatch(text)) return Tool("web_search", new { query = original }, tell: true);
        return null;
    }

    private static readonly string[] Topics = ["sobre o mar", "sobre o espaço", "sobre animais", "sobre o corpo humano", "sobre o Brasil", "sobre comida", "sobre história"];

    private static QuickCommands.Quick Tool(string name, object args, bool tell = false) =>
        new(null, name, JsonSerializer.Serialize(args, Json)) { Tell = tell };
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static QuickCommands.Quick List(string action, Match m, string original)
    {
        var items = Regex.Split(Slice(original, m.Groups["items"]), @"\s*,\s*(?:e\s+)?|\s+e\s+").Select(i => Regex.Replace(i.Trim(), @"^(?:o|a|os|as)\s+", "", RegexOptions.IgnoreCase)).Where(i => i.Length > 0);
        return Tool("manage_list", new { action, list = Slice(original, m.Groups["list"]).ToLowerInvariant(), items = string.Join(";", items) });
    }

    private static QuickCommands.Quick? Reminder(string text, string original, Group rest, DateTime now)
    {
        if (TooHard().IsMatch(DayWord().Replace(rest.Value, " "))) return null;
        var (r, o) = (rest.Value, Slice(original, rest));
        // Números por extenso viram algarismos nas duas versões, para os índices continuarem iguais.
        var words = Digits(r);
        if (words != r) { o = DigitsLike(r, o); r = words; }
        if (r.Length != o.Length) return null;

        DateTime? when = null;
        var cuts = new List<(int Start, int Length)>();
        var day = DayWord().Matches(r);
        var soon = FromNow().Match(r);
        var clocks = Clock().Matches(r).Where(c => !soon.Success || c.Index >= soon.Index + soon.Length || c.Index + c.Length <= soon.Index).ToList();
        if (day.Count > 1 || clocks.Count > 1) return null;
        if (soon.Success)
        {
            if (day.Count > 0 || clocks.Count > 0 || QuickCommands.Seconds(soon.Groups["t"].Value) is not { } s) return null;
            when = now.AddSeconds(s);
            cuts.Add((soon.Index, soon.Length));
        }
        else
        {
            if (day.Count == 1) cuts.Add((day[0].Index, day[0].Length));
            if (clocks.Count == 0) return Regex.IsMatch(r, @"\d|\b(?:dia|semana|mes|cedo|noite|tarde|manha|almoco)\b") ? null : new(AskHour);
            cuts.Add((clocks[0].Index, clocks[0].Length));
            when = At(clocks[0], day.Count == 1 ? DateOf(day[0].Value, now) : null, now);
            if (when == null || when <= now) return null;
        }
        foreach (var (start, length) in cuts.OrderByDescending(c => c.Start)) o = o.Remove(start, length).Insert(start, " ");
        var what = Trim(Regex.Replace(o, @"\s+", " "));
        if (what.Length < 2) return null; // "me lembra amanhã às oito": falta o quê
        return Tool("set_reminder", new { text = what, when = when.Value.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) });
    }

    private static string Trim(string s)
    {
        for (var i = 0; i < 4; i++)
        {
            var m = Edges().Matches(Fold(s)).Where(x => x.Length > 0).ToList();
            if (m.Count == 0) break;
            foreach (var x in m.OrderByDescending(x => x.Index)) s = s.Remove(x.Index, x.Length);
        }
        return s.Trim();
    }

    private static DateTime? DateOf(string day, DateTime now)
    {
        if (day.StartsWith("depois")) return now.Date.AddDays(2);
        if (day.StartsWith("amanha")) return now.Date.AddDays(1);
        if (day.StartsWith("hoje")) return now.Date;
        string[] names = ["domingo", "segunda", "terca", "quarta", "quinta", "sexta", "sabado"];
        var i = Array.FindIndex(names, day.Contains);
        return now.Date.AddDays((i - (int)now.DayOfWeek + 6) % 7 + 1);
    }

    /// <summary>Sem "da manhã/da tarde": hoje, a próxima vez que o relógio marcar isso; em outro dia, de 1 a 6 é à tarde. Ela repete a hora em voz alta.</summary>
    private static DateTime? At(Match m, DateTime? date, DateTime now)
    {
        if (m.Groups["noon"].Success) return (date ?? (now.Hour < 12 ? now.Date : now.Date.AddDays(1))).AddHours(12);
        if (m.Groups["mid"].Success) return (date ?? now.Date).AddDays(1);
        var h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var min = m.Groups["half"].Success ? 30 : m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        if (h > 23 || min > 59) return null;
        var part = m.Groups["part"].Value;
        if (part is "tarde" or "noite" && h < 12) h += 12;
        if (part.Length > 0 || h > 12 || h == 0)
        {
            var exact = (date ?? now.Date).AddHours(h).AddMinutes(min);
            return date == null && exact <= now ? exact.AddDays(1) : exact;
        }
        var early = (date ?? now.Date).AddHours(h).AddMinutes(min);
        if (date == null || date == now.Date)
        {
            if (early > now) return early;
            if (h < 12 && early.AddHours(12) > now) return early.AddHours(12);
            if (date != null) return null;
            early = early.AddDays(1);
        }
        return h <= 6 ? early.AddHours(12) : early;
    }

    private static string? Sum(string text)
    {
        if (!Asks.IsMatch(text)) return null;
        // Mais números do que a conta usa: há algo que o código não entendeu.
        if (Regex.Matches(text, @"\d+(?:[.,]\d+)*").Count != 2 || text.Contains(" virgula ")) return null;
        static string Plain(Group g) => g.Value.Replace(".", "").Replace(',', '.');
        if (PercentOf.Match(text) is { Success: true } p) return $"{Plain(p.Groups["b"])}*{Plain(p.Groups["a"])}/100";
        if (PercentChange.Match(text) is { Success: true } c)
        {
            var less = c.Groups["k"].Value == "desconto" || !c.Groups["k"].Success && c.Value.Contains("menos");
            if (!less && !c.Groups["k"].Success && !c.Value.Contains("mais")) return null;
            return $"{Plain(c.Groups["b"])}*(1{(less ? '-' : '+')}{Plain(c.Groups["a"])}/100)";
        }
        if (Simple.Match(text) is not { Success: true } s) return null;
        var op = s.Groups["op"].Value switch { "mais" or "+" => "+", "menos" or "-" => "-", "vezes" or "x" or "*" => "*", _ => "/" };
        return $"{Plain(s.Groups["a"])}{op}{Plain(s.Groups["b"])}";
    }

    // ---- texto ----

    /// <summary>Sem acento e em minúsculas, mas com o mesmo tamanho: o que casar aqui é recortado da fala original.</summary>
    internal static string Fold(string s) => string.Create(s.Length, s, static (span, src) =>
    {
        for (var i = 0; i < src.Length; i++)
            span[i] = src[i] is 'º' or 'ª' ? src[i] : char.IsLetter(src[i]) ? char.ToLowerInvariant(src[i].ToString().Normalize(NormalizationForm.FormD)[0]) : src[i];
    });

    internal static (string Text, string Original) Prepare(string said)
    {
        var o = Regex.Replace(said.Normalize(NormalizationForm.FormC), @"\s+", " ").Trim();
        o = o[..Tail().Match(Fold(o)).Index];
        o = o[Lead().Match(Fold(o)).Length..];
        return (Fold(o), o);
    }

    private static string Slice(string original, Group g) => original.Substring(g.Index, g.Length);
    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];

    private static readonly Dictionary<string, int> Values = BuildValues();
    private static Dictionary<string, int> BuildValues()
    {
        var d = new Dictionary<string, int> { ["cem"] = 100, ["catorze"] = 14 };
        foreach (var n in Enumerable.Range(2, 19).Concat([30, 40, 50, 60, 70, 80, 90, 200, 300, 400, 500, 600, 700, 800, 900]))
        {
            d[Fold(SpokenNumbers.Words(n))] = n;
            d[Fold(SpokenNumbers.Words(n, true))] = n;
        }
        d["cento"] = 100;
        return d;
    }

    internal static string Digits(string folded) => DigitsLike(folded, folded);

    /// <summary>"trezentos e quarenta e nove" vira "349" em <paramref name="target"/>, que tem o mesmo tamanho de <paramref name="folded"/>. "um/uma" só contam depois de dezena ou de "às".</summary>
    private static string DigitsLike(string folded, string target)
    {
        var words = Regex.Matches(folded, @"[a-z]+");
        var spans = new List<(int Start, int End, int Value)>();
        for (var i = 0; i < words.Count; i++)
        {
            int total = 0, current = 0, last = int.MaxValue, end = -1, j = i;
            while (j < words.Count)
            {
                var w = words[j].Value;
                if (end >= 0 && !Regex.IsMatch(folded[end..words[j].Index], @"^ (?:e )?$")) break;
                if (w == "e" && end >= 0) { j++; continue; }
                if (w == "mil" && total == 0) { total = Math.Max(current, 1) * 1000; current = 0; last = int.MaxValue; end = words[j].Index + w.Length; j++; continue; }
                var one = w is "um" or "uma";
                var v = one ? 1 : w == "cento" && j > 0 && words[j - 1].Value == "por" ? 0 : Values.GetValueOrDefault(w);
                if (v == 0) break;
                if (one && end < 0 && !(i > 0 && words[i - 1].Value == "as")) break;
                // Só soma do maior para o menor: "vinte e cinco" é 25, "oito e trinta" são dois números.
                var size = v >= 100 ? 100 : v >= 20 ? 10 : v >= 10 ? 5 : 1;
                if (end >= 0 && last != int.MaxValue && (size >= last || last == 5 || last == 10 && size != 1)) break;
                current += v; last = size; end = words[j].Index + w.Length; j++;
            }
            if (end < 0) continue;
            spans.Add((words[i].Index, end, total + current));
            while (i + 1 < words.Count && words[i + 1].Index < end) i++;
        }
        foreach (var (start, end, value) in Enumerable.Reverse(spans)) target = target.Remove(start, end - start).Insert(start, value.ToString(CultureInfo.InvariantCulture));
        return target;
    }
}
