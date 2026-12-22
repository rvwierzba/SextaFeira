using System.Text;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent.Learning;

/// <param name="Topic">Assunto mais provável.</param>
/// <param name="Task">De que tarefa a frase fala, mesmo que em si seja uma regra ("quando eu perguntar do tempo..."). Nulo se nenhuma, ou se não fica claro.</param>
public sealed record Route(string Topic, float Probability, string? Task, float[] Vector);

/// <summary>
/// Aprende com o uso a reconhecer o que a pessoa quer. O sentido da frase vem de um modelo de vetores; em cima dele, um
/// classificador pequeno é treinado de novo, neste computador, com os exemplos que o uso produz:
/// pedido atendido e não contestado vira exemplo; "não era isso" descarta o exemplo e, quando a pessoa explica, ensina o certo.
/// Uma versão nova só entra se passar na prova fixa (<c>?</c> em exemplos.txt), sempre comparada com o modelo original,
/// para pequenas perdas não se acumularem: no máximo uma frase a menos e erro médio até 3% maior.
/// </summary>
public sealed class Learner(ITextEmbedder embedder, ILearningStore store, ILogger<Learner> logger)
{
    private const int MaxLearned = 500;
    private const float SameRequest = 0.9f, RelatedRequest = 0.5f, Duplicate = 0.985f;

    private sealed record Item(LearnedExample Example, float[] Vector);
    private sealed record Attempt(string Text, string Topic, float[] Vector, bool Certain);

    private readonly object _lock = new();
    private readonly SemaphoreSlim _work = new(1, 1);
    private IReadOnlyList<SoftmaxClassifier.Sample> _seed = [], _proof = [];
    private List<Item> _learned = [];
    private readonly List<Item> _new = [];
    private const string General = "geral";
    private IReadOnlyList<SoftmaxClassifier.Sample> _seedAbout = [];
    private volatile SoftmaxClassifier? _model;
    private (int Right, double Loss) _original;
    private float _sharpness = 1;
    private volatile SoftmaxClassifier? _about; // de que tarefa uma regra fala
    private Attempt? _last;
    private Attempt? _mistake;

    public bool Ready => _model != null;
    public int LearnedCount { get { lock (_lock) return _learned.Count; } }
    public bool HasNews { get { lock (_lock) return _new.Count > 0; } }

    /// <summary>Lê os exemplos e treina a primeira versão. Falso se o modelo de vetores não está disponível: ela segue sem isto.</summary>
    public async Task<bool> PrepareAsync(CancellationToken ct = default)
    {
        if (Ready) return true;
        await _work.WaitAsync(ct);
        try
        {
            if (Ready) return true;
            var lines = Seed();
            var saved = store.Load().Where(e => lines.Any(l => l.Label == e.Topic)).ToList();
            var vectors = await embedder.EmbedAsync(lines.Select(l => l.Text).Concat(saved.Select(e => e.Text)).Select(Plain).ToList(), ct);
            if (vectors == null) return false;
            SoftmaxClassifier.Sample Sample(Line l, int i) => new(vectors[i], l.Label);
            _seed = lines.Select((l, i) => (l, s: Sample(l, i))).Where(x => !x.l.Proof).Select(x => x.s).ToList();
            _proof = lines.Select((l, i) => (l, s: Sample(l, i))).Where(x => x.l.Proof).Select(x => x.s).ToList();
            _seedAbout = lines.Select((l, i) => (l, i)).Where(x => !x.l.Proof && x.l.About != null).Select(x => new SoftmaxClassifier.Sample(vectors[x.i], x.l.About!)).ToList();
            lock (_lock) _learned = saved.Select((e, i) => new Item(e, vectors[lines.Count + i])).ToList();
            var proofAbout = lines.Select((l, i) => (l, i)).Where(x => x.l.Proof && x.l.About != null).Select(x => new SoftmaxClassifier.Sample(vectors[x.i], x.l.About!)).ToList();
            _about = SoftmaxClassifier.Train(_seedAbout);
            _about = SoftmaxClassifier.Train(_seedAbout, SoftmaxClassifier.Calibrate(proofAbout, _about));
            _sharpness = SoftmaxClassifier.Calibrate(_proof, Train([]));
            _original = Measure(Train([]));
            _model = Train(_learned);
            logger.LogInformation("Aprendizado pronto: {Learned} exemplos do uso, acerta {Right} de {Total} na prova.", saved.Count, Score(_model), _proof.Count);
            return true;
        }
        finally { _work.Release(); }
    }

    /// <summary>Do que a fala trata, ou nulo se não dá para saber (sem o modelo de vetores, ou fala curta demais).</summary>
    public async Task<Route?> RouteAsync(string text, CancellationToken ct = default)
    {
        if (_model is not { } model || WakeWord.Normalize(text).Split(' ').Length < 2) return null;
        if (await embedder.EmbedAsync([Plain(text)], ct) is not [var vector]) return null;
        var all = model.Predict(vector);
        var about = _about!.Predict(vector)[0];
        return new Route(all[0].Label, all[0].Probability, about.Label != General && about.Probability >= 0.5f ? about.Label : null, vector);
    }

    /// <summary>A transcrição vem com maiúsculas e ponto; os exemplos, não. Sem igualar, "pasta Contratos" mudava de assunto.</summary>
    internal static string Plain(string text) => text.ToLowerInvariant().Trim(' ', '.', '!', '…');

    public async Task<IReadOnlyList<float>> SimilarityAsync(float[] to, IReadOnlyList<string> texts, CancellationToken ct = default) =>
        texts.Count > 0 && await embedder.EmbedAsync(texts.Select(Plain).ToList(), ct) is { } vectors ? vectors.Select(v => SoftmaxClassifier.Dot(to, v)).ToList() : [];

    // ── O que o uso ensina ───────────────────────────────────────────────────

    /// <summary>A pessoa falou de novo: se não repetiu nem reclamou, o pedido anterior foi bem atendido.</summary>
    public void Heard(Route route)
    {
        lock (_lock)
        {
            if (_last is not { } last) return;
            _last = null;
            if (route.Topic == Topics.Wrong && route.Probability >= 0.5f) { _mistake = last; return; }
            if (SoftmaxClassifier.Dot(route.Vector, last.Vector) >= SameRequest) return; // teve de repetir: algo não funcionou
            var praised = route.Topic == Topics.Right && route.Probability >= 0.5f;
            Learn(last.Text, last.Topic, last.Vector, last.Certain || praised ? 1 : 0.5f);
        }
    }

    /// <summary>A fala foi atendida com uma ferramenta deste assunto.</summary>
    /// <param name="certain">Reconhecida por código, e não escolhida pelo modelo de linguagem.</param>
    public void Served(string text, Route route, string topic, bool certain)
    {
        lock (_lock)
        {
            // Depois de um "não era isso", o pedido refeito mostra o que a primeira frase queria dizer.
            if (_mistake is { } mistake && mistake.Topic != topic && SoftmaxClassifier.Dot(mistake.Vector, route.Vector) >= RelatedRequest)
                Learn(mistake.Text, topic, mistake.Vector, 1);
            _mistake = null;
            _last = new Attempt(text, topic, route.Vector, certain);
        }
    }

    private void Learn(string text, string topic, float[] vector, float weight)
    {
        if (text.Length > 200) return;
        var item = new Item(new LearnedExample(text, topic, weight, DateTime.UtcNow), vector);
        if (_learned.Concat(_new).Any(i => i.Example.Topic == topic && i.Example.Weight >= weight && SoftmaxClassifier.Dot(i.Vector, vector) >= Duplicate)) return;
        _new.Add(item);
    }

    /// <summary>Treina com as novidades. Roda quando ninguém está falando. Devolve quantos exemplos entraram.</summary>
    public async Task<int> RetrainAsync(CancellationToken ct = default)
    {
        if (_model is not { } current) return 0;
        await _work.WaitAsync(ct);
        try
        {
            List<Item> news, known;
            lock (_lock) (news, known) = ([.. _new], [.. _learned]);
            if (news.Count == 0) return 0;
            var accepted = 0;
            // Todos juntos; se a prova piorar, um por um, para um exemplo ruim não derrubar os bons. Recusado, tenta com peso menor.
            foreach (var group in Better(news) ? [news] : news.Select(n => new List<Item> { n }))
            {
                ct.ThrowIfCancellationRequested();
                var fits = new[] { 1f, 0.5f, 0.25f }.Select(w => group.Select(g => g with { Example = g.Example with { Weight = g.Example.Weight * w } }).ToList()).FirstOrDefault(Better);
                if (fits == null) { logger.LogInformation("Aprendizado: um exemplo piorava a prova e ficou de fora."); continue; }
                known = With(known, fits);
                accepted += fits.Count;
                current = Train(known);
            }
            lock (_lock)
            {
                _new.RemoveAll(news.Contains);
                _learned = known;
            }
            _model = current;
            if (accepted > 0) store.Save(known.Select(i => i.Example).ToList());
            logger.LogInformation("Aprendizado: {Accepted} de {Count} exemplos novos; {Right} de {Total} na prova.", accepted, news.Count, Score(current), _proof.Count);
            return accepted;

            bool Better(List<Item> group)
            {
                var (right, loss) = Measure(Train(With(known, group)));
                return right >= _original.Right - 1 && loss <= _original.Loss * 1.03;
            }
        }
        finally { _work.Release(); }
    }

    /// <summary>Junta os novos, tirando os antigos que diziam o contrário e, no limite, os mais velhos.</summary>
    private static List<Item> With(List<Item> known, List<Item> news) =>
        known.Where(k => !news.Any(n => SoftmaxClassifier.Dot(n.Vector, k.Vector) >= Duplicate)).Concat(news).OrderByDescending(i => i.Example.AtUtc).Take(MaxLearned).ToList();

    private SoftmaxClassifier Train(IEnumerable<Item> learned) =>
        SoftmaxClassifier.Train([.. _seed, .. learned.Select(i => new SoftmaxClassifier.Sample(i.Vector, i.Example.Topic, i.Example.Weight))], _sharpness);

    private int Score(SoftmaxClassifier model) => Measure(model).Right;

    private (int Right, double Loss) Measure(SoftmaxClassifier model) =>
        (_proof.Count(p => model.Predict(p.Vector)[0].Label == p.Label), model.Loss(_proof));

    /// <summary>O que a versão atual responde em cada frase da prova.</summary>
    public IReadOnlyList<(string Label, IReadOnlyList<(string Label, float Probability)> Said)> Proof() =>
        _model is { } m ? _proof.Select(p => (p.Label, m.Predict(p.Vector))).ToList() : [];

    /// <param name="About">A tarefa de que a frase fala, ou "geral". Nulo quando não se aplica.</param>
    public sealed record Line(string Label, string? About, string Text, bool Proof);

    public static IReadOnlyList<Line> Seed()
    {
        using var reader = new StreamReader(typeof(Learner).Assembly.GetManifestResourceStream("learning.exemplos")!, Encoding.UTF8);
        return reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n').Where(l => l.Contains(" | ") && !l.StartsWith('#')).Select(l =>
        {
            var parts = l.TrimStart('?', ' ').Split(" | ", 2);
            var label = parts[0].Trim().Split(':');
            var about = label.Length > 1 ? label[1] : Topics.IsTask(label[0]) ? label[0] : label[0] is Topics.Style or Topics.Forbid or Topics.Undo ? General : null;
            return new Line(label[0], about, parts[1].Trim(), l.StartsWith('?'));
        }).ToList();
    }
}
