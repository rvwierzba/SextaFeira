using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent.Learning;

/// <summary>
/// A experiência dela com o próprio trabalho: que caminho resolveu cada pedido, o que falhou e como foi corrigido.
/// O modelo de linguagem não muda; o que muda é o que ela põe na frente dele.
/// <list type="bullet">
/// <item>Pedido parecido com um que deu certo: o caminho aparece como exemplo na nota da fala.</item>
/// <item>"Não era isso" seguido do pedido certo: a frase original passa a levar ao caminho certo.</item>
/// <item>Caminho ensinado, ou o mesmo pedido sempre resolvido igual: vira reflexo, e a consulta sai sem esperar o modelo decidir.</item>
/// <item>As palavras da pessoa ganham sentido: se "rancho" era a lista de compras, continua sendo nos próximos pedidos.</item>
/// <item>Cada acerto alonga a vida da experiência; erro e desuso a apagam.</item>
/// </list>
/// Ela só sugere: proibições, confirmação e as regras de cada ferramenta continuam no código e valem do mesmo jeito.
/// </summary>
public sealed partial class ExperienceMemory(ITextEmbedder embedder, IExperienceStore store, ILogger<ExperienceMemory> logger, Func<DateTime>? clock = null)
{
    public const int Max = 300;
    /// <summary>Parecido o bastante para servir de exemplo.</summary>
    public const float Similar = 0.6f;
    /// <summary>Parecido o bastante para decidir que é tarefa, e de que assunto.</summary>
    public const float Close = 0.8f;
    private const float CloseToTaught = 0.8f, WordsWeight = 0.25f;
    private const float Repeated = 0.9f, Related = 0.4f, Same = 0.985f;
    private const int ReflexWins = 2;
    private const double HalfLifeDays = 45, Forgotten = 0.15;

    private sealed record Item(Experience Experience, float[] Vector);
    private sealed record Attempt(string Text, float[] Vector, string? Tool, string? Arguments, bool Known, bool Chat, IReadOnlyList<Experience> Shown);
    public sealed record Recalled(Experience Experience, float Similarity);

    private readonly object _lock = new();
    private readonly SemaphoreSlim _preparing = new(1, 1);
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private List<Item> _items = [];
    private Attempt? _last, _mistake;
    private bool _corrected; // a própria reclamação já trouxe o pedido certo
    private static readonly Lazy<Func<string, double>> Rarity = new(MeasureRarity);
    private volatile bool _ready;

    public bool Ready => _ready;
    public IReadOnlyList<Experience> All { get { lock (_lock) return _items.Select(i => i.Experience).ToList(); } }

    /// <summary>Lê o que ficou guardado. Falso sem o modelo de vetores: ela segue sem isto.</summary>
    public async Task<bool> PrepareAsync(CancellationToken ct = default)
    {
        if (_ready) return true;
        await _preparing.WaitAsync(ct);
        try
        {
            if (_ready) return true;
            var saved = store.Load().Where(e => Strength(e) >= Forgotten).ToList();
            var vectors = saved.Count == 0 ? [] : await embedder.EmbedAsync(saved.Select(e => Learner.Plain(e.Text)).ToList(), ct);
            if (vectors == null) return false;
            lock (_lock) _items = saved.Select((e, i) => new Item(e, vectors[i])).ToList();
            logger.LogInformation("Experiência pronta: {Count} caminhos guardados.", saved.Count);
            return _ready = true;
        }
        finally { _preparing.Release(); }
    }

    // ── Usar ─────────────────────────────────────────────────────────────────

    /// <summary>Os caminhos que resolveram pedidos parecidos, do mais útil para o menos.</summary>
    public IReadOnlyList<Recalled> Recall(string text, float[] vector, int limit = 2)
    {
        lock (_lock)
            return _items.Where(i => i.Experience.Wins > i.Experience.Losses)
                .Select(i => (Found: new Recalled(i.Experience, Likeness(i, text, vector)), Strength: Strength(i.Experience)))
                .Where(x => x.Found.Similarity >= Similar).OrderByDescending(x => x.Found.Similarity * (0.7 + 0.3 * x.Strength)).Take(limit).Select(x => x.Found).ToList();
    }

    /// <summary>
    /// Semelhança de sentido, mais um empurrão pelas palavras raras em comum: "moedinha laranja" diz mais do que "quanto tá",
    /// e o modelo de vetores não conhece o apelido que a pessoa inventou.
    /// </summary>
    private static float Likeness(Item item, string text, float[] vector)
    {
        var said = Words(text).ToHashSet();
        var known = Words(item.Experience.Text).Distinct().ToList();
        return SoftmaxClassifier.Dot(vector, item.Vector) + WordsWeight * (float)(known.Where(said.Contains).Sum(Rarity.Value) / Math.Max(1e-6, known.Sum(Rarity.Value)));
    }

    /// <summary>Quanto cada palavra é rara nos pedidos comuns (os exemplos do classificador).</summary>
    private static Func<string, double> MeasureRarity()
    {
        var lines = Learner.Seed().Select(l => Words(l.Text).ToHashSet()).ToList();
        var count = lines.SelectMany(l => l).GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count());
        return w => Math.Log((lines.Count + 1.0) / (count.GetValueOrDefault(w) + 1));
    }

    /// <summary>O caminho já conhecido para este pedido, ou nulo na menor dúvida.</summary>
    public Experience? Reflex(string text, float[] vector) => Repeat(text) ?? FromLesson(text, vector);

    /// <summary>A pessoa ensinou o que ela quer dizer com isto, e agora disse de outro jeito.</summary>
    private Experience? FromLesson(string text, float[] vector)
    {
        lock (_lock)
        {
            var alike = _items.Where(i => i.Experience is { Taught: true, Arguments: not null, Losses: 0 }).Select(i => (i.Experience, Like: Likeness(i, text, vector))).OrderByDescending(x => x.Like).Take(2).ToList();
            if (alike.Count == 0 || alike[0].Like < CloseToTaught || alike.Count > 1 && alike[0].Like - alike[1].Like < 0.05f && alike[1].Experience.Arguments != alike[0].Experience.Arguments) return null;
            var lesson = alike[0].Experience;
            // Dado que estava na frase ensinada tem de estar nesta: "tempo em Curitiba" não responde por "tempo em Recife".
            var (known, now) = (Words(lesson.Text), Words(text));
            return Values(lesson.Arguments!).SelectMany(v => Words(v.Value)).Any(w => known.Contains(w) && !now.Contains(w)) ? null : lesson;
        }
    }

    /// <summary>Troca as palavras da pessoa pelo que ela já explicou: lista "rancho" vira "compras", cidade "terrinha" vira "Curitiba".</summary>
    public string Translate(string tool, string argumentsJson)
    {
        List<Experience> lessons;
        lock (_lock) lessons = _items.Select(i => i.Experience).Where(e => e is { Taught: true, Arguments: not null } && e.Tool == tool && e.Losses == 0).ToList();
        if (lessons.Count == 0) return argumentsJson;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(argumentsJson) is not System.Text.Json.Nodes.JsonObject args) return argumentsJson;
            var changed = false;
            foreach (var (name, value) in Values(argumentsJson))
            {
                var said = Words(value);
                if (said.Length == 0) continue;
                var meaning = lessons.Where(l => said.All(Words(l.Text).Contains)).SelectMany(l => Values(l.Arguments!).Where(v => v.Name == name && !Words(v.Value).Any(Words(l.Text).Contains))).Select(v => v.Value).Distinct().ToList();
                if (meaning is not [var only]) continue; // dois sentidos: não adivinha
                args[name] = only;
                changed = true;
            }
            return changed ? args.ToJsonString(Readable) : argumentsJson;
        }
        catch (JsonException) { return argumentsJson; }
    }

    private static List<(string Name, string Value)> Values(string argumentsJson)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        return doc.RootElement.ValueKind != JsonValueKind.Object ? [] : doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => (p.Name, p.Value.GetString()!)).ToList();
    }

    /// <summary>As mesmas palavras, sempre resolvidas do mesmo jeito.</summary>
    private Experience? Repeat(string text)
    {
        var words = Words(text);
        if (words.Length < 3) return null; // "e amanhã?" depende da conversa
        lock (_lock)
        {
            var known = _items.Select(i => i.Experience).Where(e => Words(e.Text).SequenceEqual(words)).ToList();
            return known is [{ Arguments: not null, Losses: 0 } only] && (only.Taught || only.Wins >= ReflexWins) ? only : null;
        }
    }

    /// <summary>O exemplo que o modelo lê. Curto: é lido a cada fala.</summary>
    public static string Describe(IReadOnlyList<Recalled> recalled) =>
        "pedidos parecidos que deram certo: " + string.Join("; ", recalled.Select(r => $"\"{r.Experience.Text}\" → {r.Experience.Tool}{r.Experience.Arguments}"));

    /// <summary>Sem isto, a busca vinha certa e o modelo respondia "de qual empresa você fala?".</summary>
    public static string Meaning(Experience lesson) => $"com \"{lesson.Text}\" a pessoa quer dizer: {string.Join(", ", Values(lesson.Arguments!).Select(v => Operator().Replace(v.Value, "")))}";

    // ── Aprender ─────────────────────────────────────────────────────────────

    /// <summary>A pessoa falou de novo: é aí que se sabe se a fala anterior foi bem atendida.</summary>
    /// <param name="answering">Ela tinha acabado de fazer uma pergunta: "não" é resposta, e não reclamação.</param>
    public void Heard(Route route, string text, bool answering)
    {
        lock (_lock)
        {
            if (!_ready || _last is not { } last) return; // antes de ler o que está guardado, gravar apagaria tudo
            _last = null;
            var wrong = route.Topic == Topics.Wrong && route.Probability >= 0.5f;
            // "Quer que eu conte uma piada?" "Não, vê o tempo": recusou a oferta. O papo de antes não era um pedido.
            var offer = answering && last.Chat && !last.Text.Contains('?');
            _corrected = !wrong && !offer && (Topics.IsTask(route.Topic) || route.Topic == Topics.Later) && route.Probability >= 0.5f && No().IsMatch(WakeWord.Normalize(text));
            if (wrong || _corrected)
            {
                _mistake = last;
                Change(last, e => e with { Losses = e.Losses + 1 }, Repeated);
                return;
            }
            // Ela não entendeu e perguntou: a resposta explica a frase de antes.
            if (answering && last.Tool == null && !last.Chat) _mistake = last;
            if (SoftmaxClassifier.Dot(route.Vector, last.Vector) >= Repeated) return; // refez o pedido: não se sabe se serviu
            if (last.Tool == null) return;
            Change(last, e => e with { Wins = e.Wins + 1, UsedUtc = _now() });
            if (!last.Known) Learn(last.Text, last.Vector, last.Tool, last.Arguments); // o que o código já reconhece não precisa de exemplo
        }
    }

    /// <summary>Como a fala foi atendida. Sem ferramenta, <paramref name="tool"/> é nulo.</summary>
    /// <param name="known">O código já reconhecia o pedido: não precisa de exemplo.</param>
    /// <param name="arguments">Nulo quando os dados não podem ser reaproveitados (ver <see cref="Reusable"/>).</param>
    public void Did(string text, Route route, string? tool, string? arguments, bool known, IReadOnlyList<Recalled>? shown = null)
    {
        lock (_lock)
        {
            if (!_ready || route.Topic == Topics.Wrong && !_corrected) return; // a correção vem na próxima fala
            if (_mistake is { } mistake && tool != null && (tool != mistake.Tool || arguments != mistake.Arguments)
                && (_corrected || SoftmaxClassifier.Dot(mistake.Vector, route.Vector) >= Related))
            {
                _items.RemoveAll(i => SoftmaxClassifier.Dot(i.Vector, mistake.Vector) >= Same); // o caminho que deu errado sai
                Learn(mistake.Text, mistake.Vector, tool, arguments, taught: true);
                known = true; // a explicação já se entende sozinha: guardar o apelido basta
            }
            _mistake = null;
            _corrected = false;
            _last = text.Length > 200 ? null : new Attempt(text, route.Vector, tool, arguments, known, !Topics.IsTask(route.Topic) && route.Probability >= 0.5f, shown?.Select(s => s.Experience).ToList() ?? []);
        }
    }

    private void Learn(string text, float[] vector, string tool, string? arguments, bool taught = false)
    {
        if (text.Length > 200 || _items.Any(i => i.Experience.Tool == tool && i.Experience.Arguments == arguments && SoftmaxClassifier.Dot(i.Vector, vector) >= Same)) return;
        _items.Add(new Item(new Experience(text.Trim(), tool, arguments, 1, 0, _now(), _now(), taught), vector));
        Keep();
    }

    /// <summary>Premia ou castiga as experiências que levaram a este resultado.</summary>
    /// <param name="alike">Quão parecido o pedido precisa ser: um exemplo puxado para o pedido errado não fica errado por isso.</param>
    private void Change(Attempt attempt, Func<Experience, Experience> change, float alike = 0)
    {
        var changed = false;
        for (var i = 0; i < _items.Count; i++)
        {
            var e = _items[i].Experience;
            var guided = e.Tool == attempt.Tool && (attempt.Shown.Any(s => s.Text == e.Text && s.Tool == e.Tool) || e.Arguments == attempt.Arguments && SoftmaxClassifier.Dot(_items[i].Vector, attempt.Vector) >= Same);
            if (!guided || SoftmaxClassifier.Dot(_items[i].Vector, attempt.Vector) < alike) continue;
            _items[i] = _items[i] with { Experience = change(e) };
            changed = true;
        }
        if (changed) Keep();
    }

    /// <summary>Esquece o que não serve mais e grava o resto.</summary>
    private void Keep()
    {
        _items = _items.Where(i => Strength(i.Experience) >= Forgotten && i.Experience.Losses < i.Experience.Wins + 1)
            .OrderByDescending(i => Strength(i.Experience)).Take(Max).ToList();
        store.Save(_items.Select(i => i.Experience).ToList());
    }

    /// <summary>De 0 a 1: quanto acerta, caindo com o desuso. Cada acerto alonga a vida, como numa revisão espaçada.</summary>
    private double Strength(Experience e) =>
        (e.Wins + 1.0) / (e.Wins + e.Losses + 2) * Math.Pow(0.5, Math.Max(0, (_now() - e.UsedUtc).TotalDays) / (HalfLifeDays * (1 + Math.Min(e.Wins, 8))));

    // ── O que pode ser guardado ──────────────────────────────────────────────

    /// <summary>
    /// Os dados da chamada, se servirem para outra vez. Número que a pessoa não disse é data calculada ou código interno: envelhece.
    /// Com texto de terceiros na conversa, só vale o que a própria pessoa falou: um e-mail não pode ensinar nada a ela.
    /// </summary>
    public static string? Reusable(string argumentsJson, string spoken, bool externalAround)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || argumentsJson.Length > 200) return null;
            var said = Words(spoken);
            foreach (var word in doc.RootElement.EnumerateObject().SelectMany(p => Words(Operator().Replace(p.Value.ToString(), " "))))
                if ((externalAround || word.Any(char.IsDigit)) && !said.Contains(word)) return null;
            return JsonSerializer.Serialize(doc.RootElement, Readable);
        }
        catch (JsonException) { return null; }
    }

    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string[] Words(string text) => WakeWord.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();

    [GeneratedRegex(@"^(?:nao|errado|ta errado)\b(?! (?:sei|esquec\w*|precisa|deixa))")]
    private static partial Regex No();
    // "from:marina": o comando de busca é do Gmail, só o resto é dado.
    [GeneratedRegex(@"\b(?:from|to|subject):")]
    private static partial Regex Operator();
}
