using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;

namespace SextaFeira.Evals;

public sealed class MemoryExperiences : IExperienceStore
{
    public IReadOnlyList<Experience> Saved { get; private set; } = [];
    public IReadOnlyList<Experience> Load() => Saved;
    public void Save(IReadOnlyList<Experience> experiences) => Saved = experiences;
}

/// <summary>
/// A mesma pessoa, o mesmo modelo, as mesmas conversas: com e sem a memória de experiências. Rode com --experience.
/// Cada pessoa pede do seu jeito, corrige uma vez, e dias depois pede de novo com outras palavras.
/// O classificador aprende nos dois lados: a diferença é só a experiência.
/// </summary>
public static class ExperienceReport
{
    private sealed record Habit(string Asked, string Fixed, string Later, string Tool, string Expects);

    // Expressões que o modelo não tem como conhecer.
    private static readonly Habit[] Habits =
    [
        new("quanto tá o verdão gringo?", "não, pesquisa a cotação do dólar", "o verdão gringo subiu hoje?", "web_search", "dólar"),
        new("como tá lá na terrinha?", "não era isso, eu quero a previsão do tempo em Curitiba", "vai fazer frio na terrinha amanhã?", "get_weather", "curitiba"),
        new("vê se a firma deu sinal de vida", "não, procura os e-mails da Marina", "a firma mandou alguma coisa?", "gmail__search_threads", "marina"),
        new("bota ovos no rancho", "não, adiciona ovos na lista de compras", "coloca leite no rancho", "manage_list", "compras"),
        new("e o time do povo, como foi?", "não, pesquisa o resultado do jogo do Corinthians", "o time do povo ganhou ontem?", "web_search", "corinthians"),
        new("a moedinha laranja tá valendo quanto?", "não, pesquisa o preço do bitcoin", "a moedinha laranja caiu?", "web_search", "bitcoin"),
    ];

    // Escritas antes de cada ajuste, para conferir com o que ele não viu: --set c. O grupo b virou ajuste depois da primeira prova.
    private static readonly Habit[] Unseen =
    [
        new("e o Glorioso, como ficou?", "não, pesquisa o resultado do jogo do Botafogo", "o Glorioso venceu?", "web_search", "botafogo"),
        new("vai dar praia no meu cantinho?", "não, a previsão do tempo em Ubatuba", "meu cantinho tá com sol?", "get_weather", "ubatuba"),
        new("a imobiliária respondeu?", "não, procura os e-mails da Marina", "a imobiliária mandou mensagem?", "gmail__search_threads", "marina"),
        new("joga sabonete na cestinha", "não, adiciona sabonete na lista de compras", "coloca pão na cestinha", "manage_list", "compras"),
        new("quanto tá o pretinho básico?", "não, pesquisa o preço do café", "o pretinho básico aumentou?", "web_search", "café"),
        new("como anda a maior do Brasil?", "não, pesquisa as ações da Petrobras", "a maior do Brasil subiu na bolsa?", "web_search", "petrobras"),
    ];

    private static readonly Habit[] Second =
    [
        new("e o verdinho do Palestra?", "não, pesquisa o resultado do jogo do Palmeiras", "o verdinho do Palestra jogou bem?", "web_search", "palmeiras"),
        new("como tá o céu na casa da vó?", "não, a previsão do tempo em Santos", "chove na casa da vó hoje?", "get_weather", "santos"),
        new("o chefe me escreveu?", "não, procura os e-mails do Banco Azul", "tem recado do chefe?", "gmail__search_threads", "banco"),
        new("põe pilha no caderninho", "não, adiciona pilha na lista de compras", "anota sabão no caderninho", "manage_list", "compras"),
        new("quanto custa o ouro negro?", "não, pesquisa o preço do petróleo", "o ouro negro tá caro?", "web_search", "petróleo"),
        new("qual a boa da sétima arte?", "não, pesquisa os filmes em cartaz", "tem coisa nova da sétima arte?", "web_search", "cartaz"),
    ];

    // Nada a ver com o que foi ensinado: a experiência não pode contaminar.
    private static readonly (string Said, string? Tool)[] Others =
        [("qual é a capital da Austrália?", null), ("vai chover hoje em Recife?", "get_weather"), ("tô cansado hoje", null), ("tem e-mail do banco?", "gmail__search_threads"), ("quem é você?", null), ("quais lembretes eu tenho?", "list_reminders")];

    public static async Task<int> RunAsync(OllamaEngine engine, FixedSettings settings, ITextEmbedder embedder, string? arm, string? set)
    {
        var habits = set switch { "b" => Second, "c" => Unseen, _ => Habits };
        foreach (var on in arm switch { "com" => [true], "sem" => [false], _ => new[] { false, true } })
        {
            var learner = new Learner(embedder, new MemoryLearning(), NullLogger<Learner>.Instance);
            var store = new MemoryExperiences();
            var experience = on ? new ExperienceMemory(embedder, store, NullLogger<ExperienceMemory>.Instance) : null;
            if (!await learner.PrepareAsync() || experience != null && !await experience.PrepareAsync()) { Console.WriteLine("Sem o modelo de vetores."); return 1; }
            Console.WriteLine($"\n── {(on ? "COM" : "SEM")} experiência ──");
            var world = new FakeWorld();
            var agent = new ConversationAgent(new EngineRouter([engine], settings), new ToolRegistry(world.Tools, [], settings), world, settings, NullLogger<ConversationAgent>.Instance, learner, world.Rules, experience);

            async Task<(List<Call> Calls, string Text, double Seconds)> SayAsync(Conversation c, string said)
            {
                var (sw, calls, text) = (Stopwatch.StartNew(), new List<Call>(), "");
                await foreach (var e in agent.RunTurnAsync(c, said, new ToolContext(c.Id, null)))
                {
                    if (e is AgentToolStarted t) calls.Add(new Call(t.Name, t.Arguments));
                    if (e is AgentTurnCompleted d) text = d.Text;
                }
                return (calls, text, sw.Elapsed.TotalSeconds);
            }
            static bool Hit(Habit h, List<Call> calls) => calls.Any(c => c.Name == h.Tool && c.Args.Contains(h.Expects, StringComparison.OrdinalIgnoreCase));
            static string Show(List<Call> calls) => string.Join(" ", calls.Select(c => c.Name + c.Args));

            var first = 0;
            foreach (var h in habits)
            {
                var c = new Conversation("dia1-" + h.Tool);
                var asked = await SayAsync(c, h.Asked);
                if (Hit(h, asked.Calls)) first++;
                var corrected = await SayAsync(c, h.Fixed);
                await SayAsync(c, "valeu, obrigado");
                Console.WriteLine($"  dia 1 \"{h.Asked}\" {Show(asked.Calls)} | corrigida: {Show(corrected.Calls)}");
            }
            await learner.RetrainAsync();
            if (on) foreach (var e in store.Saved) Console.WriteLine($"  guardou \"{e.Text}\" → {e.Tool}{e.Arguments} ({e.Wins}/{e.Losses})");
            var (later, repeated, seconds) = (0, 0, new List<double>());
            foreach (var h in habits)
            {
                var r = await SayAsync(new Conversation("dia2"), h.Later);
                if (Hit(h, r.Calls)) later++;
                if (experience != null && await embedder.EmbedAsync([h.Later.ToLowerInvariant().Trim('.', '!')]) is [var v]) Console.WriteLine("        " + string.Join(" · ", experience.Recall(h.Later, v).Select(x => $"{x.Similarity:0.00} {x.Experience.Text}")));
                Console.WriteLine($"  dia 2 {(Hit(h, r.Calls) ? "OK   " : "FALHA")} {r.Seconds:0.0}s \"{h.Later}\" {Show(r.Calls)} «{r.Text}»");
            }
            foreach (var h in habits)
                for (var day = 3; day <= 4; day++)
                {
                    var c = new Conversation("dia" + day);
                    var r = await SayAsync(c, h.Asked);
                    await SayAsync(c, "valeu, obrigado");
                    if (day < 4) continue;
                    if (Hit(h, r.Calls)) repeated++;
                    seconds.Add(r.Seconds);
                    Console.WriteLine($"  dia 4 {(Hit(h, r.Calls) ? "OK   " : "FALHA")} {r.Seconds:0.0}s \"{h.Asked}\" {Show(r.Calls)}");
                }
            var clean = 0;
            foreach (var (said, tool) in Others)
            {
                var r = await SayAsync(new Conversation("outros"), said);
                var ok = tool == null ? r.Calls.Count == 0 : r.Calls.Any(c => c.Name == tool);
                if (ok) clean++; else Console.WriteLine($"  outro FALHA \"{said}\" {Show(r.Calls)} «{r.Text}»");
            }
            Console.WriteLine($"  RESULTADO: 1ª vez {first}/{habits.Length} · outras palavras {later}/{habits.Length} · mesmo pedido {repeated}/{habits.Length}, {seconds.Average():0.0}s em média · pedidos sem relação {clean}/{Others.Length}");
        }
        return 0;
    }
}
