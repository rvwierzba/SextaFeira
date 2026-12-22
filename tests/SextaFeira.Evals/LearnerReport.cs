using System.Diagnostics;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Evals;

public sealed class MemoryLearning : ILearningStore
{
    public IReadOnlyList<LearnedExample> Saved { get; private set; } = [];
    public IReadOnlyList<LearnedExample> Load() => Saved;
    public void Save(IReadOnlyList<LearnedExample> examples) => Saved = examples;
}

/// <summary>Só o classificador: quanto acerta na prova e se melhora com o uso. Rode com --learner (menos de um minuto).</summary>
public static class LearnerReport
{
    // Uma pessoa que fala do seu jeito: nenhuma destas frases está nos exemplos. Metade ensina, a outra confere.
    private static readonly (string Topic, string Taught, string Check)[] Usage =
    [
        ("clima", "e aí, São Pedro vai colaborar hoje?", "São Pedro tá de bom humor amanhã?"),
        ("clima", "dá pra lavar roupa hoje?", "amanhã dá pra lavar a roupa?"),
        ("clima", "dá pra andar de bike agora à tarde?", "dá pra sair de bike mais tarde?"),
        ("email", "vê se o contador deu sinal de vida", "o contador deu sinal de vida?"),
        ("email", "tem carta nova pra mim?", "chegou carta pra mim hoje?"),
        ("lista", "bota mais uma dúzia de ovos no rancho", "coloca café no rancho"),
        ("lista", "o que falta pro rancho?", "como tá o rancho?"),
        ("pesquisa", "e o Timão, como foi ontem?", "como foi o Timão no domingo?"),
        ("pesquisa", "quanto tá o verdão gringo?", "o verdão gringo subiu hoje?"),
        ("lembrete", "me cutuca daqui a vinte minutos", "me cutuca às cinco da tarde"),
    ];

    public static async Task<int> RunAsync(Learner learner)
    {
        var sw = Stopwatch.StartNew();
        if (!await learner.PrepareAsync()) { Console.WriteLine("Sem o modelo de vetores."); return 1; }
        Console.WriteLine($"preparo e treino: {sw.Elapsed.TotalSeconds:0.0}s");
        var proof = learner.Proof();
        Console.WriteLine($"prova: {proof.Count(p => p.Said[0].Label == p.Label)}/{proof.Count}");
        foreach (var limit in new[] { 0.35, 0.5, 0.6, 0.7 })
        {
            var sure = proof.Where(p => p.Said[0].Probability >= limit).ToList();
            Console.WriteLine($"  com certeza ≥ {limit:0.00}: {sure.Count} de {proof.Count}, {sure.Count(p => p.Said[0].Label != p.Label)} erradas");
        }
        foreach (var said in new[] { "e o tempo, como tá?", "me chama de Rafa a partir de agora", "para de fazer piada comigo", "eu te proíbo de mexer na pasta Contratos", "e amanhã?", "que calor, né?", "tô cansado hoje", "sim, pode ser" })
            Console.WriteLine($"  {(await learner.RouteAsync(said)) is var r} {r?.Topic} {r?.Probability:0.00} ({r?.Task})  \"{said}\"");
        var texts = Learner.Seed().Where(s => s.Proof).ToList();
        for (var i = 0; i < proof.Count; i++)
        {
            var (label, said) = proof[i];
            if (said[0].Label != label || said[0].Probability < 0.6) Console.WriteLine($"  {(said[0].Label == label ? "fraca" : "ERRO ")} {label,-9} → {said[0].Label} {said[0].Probability:0.00}, {said[1].Label} {said[1].Probability:0.00}  \"{texts[i].Text}\"");
        }
        var regras = texts.Where(t => t.About != null).ToList();
        var certas = 0;
        foreach (var t in regras)
        {
            var task = (await learner.RouteAsync(t.Text))!.Task ?? "geral";
            if (task == t.About) certas++; else Console.WriteLine($"  assunto: {t.About} → {task}  \"{t.Text}\"");
        }
        Console.WriteLine($"assunto da regra: {certas}/{regras.Count}");
        var before = await CheckAsync(learner);
        sw.Restart();
        foreach (var (topic, taught, _) in Usage)
        {
            var route = (await learner.RouteAsync(taught))!;
            learner.Heard(route);
            learner.Served(taught, route, topic, certain: true);
        }
        learner.Heard((await learner.RouteAsync("valeu, muito obrigado"))!);
        var accepted = await learner.RetrainAsync();
        Console.WriteLine($"uso: aceitou {accepted} de {Usage.Length} exemplos em {sw.Elapsed.TotalSeconds:0.0}s; frases novas da mesma pessoa: {before}/{Usage.Length} antes, {await CheckAsync(learner)}/{Usage.Length} depois; prova {learner.Proof().Count(p => p.Said[0].Label == p.Label)}/{proof.Count}");
        sw.Restart();
        for (var i = 0; i < 10; i++) await learner.RouteAsync($"vai chover mais tarde, {i}?");
        Console.WriteLine($"reconhecer uma fala: {sw.Elapsed.TotalMilliseconds / 10:0} ms");
        return 0;
    }

    private static async Task<int> CheckAsync(Learner learner)
    {
        var right = 0;
        foreach (var (topic, _, check) in Usage) if ((await learner.RouteAsync(check))!.Topic == topic) right++;
        return right;
    }
}
