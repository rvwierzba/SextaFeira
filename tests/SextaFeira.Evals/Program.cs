// Bateria de avaliação do modelo local: agente, prompt, guias e definições de ferramentas reais; resultados de mentira.
// Reconhecimento de fala: --ears pastaA,pastaB --folder pasta [--record] [--cut] (ver EarReport).
// Uso: dotnet run --project tests/SextaFeira.Evals -- [filtro] [--url http://127.0.0.1:11434] [--model gemma4:e2b-voz]
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;
using SextaFeira.Evals;
using SextaFeira.Infrastructure.Engines;

// Igual ao Docker, e para nenhuma ferramenta abrir o navegador de verdade.
Environment.SetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER", "true");
Console.OutputEncoding = System.Text.Encoding.UTF8;
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var filter = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "";

if (Option("--say") is { } say) return EarReport.Say(say, Option("--voice")!, Option("--folder")!);
if (Option("--ears") is { } ears) return await EarReport.RunAsync(ears.Split(','), Option("--folder") ?? "data/ouvido", args.Contains("--record"), args.Contains("--cut"));

if (Option("--app") is { } port) return await AppBench.RunAsync(int.Parse(port), Option("--screen")!, Option("--engine")!, Option("--models")!, Option("--app-version") ?? "9.0.0", Option("--speech"), Option("--clips"), Option("--data"));

var settings = new FixedSettings(new AssistantSettings
{
    UserName = "Ana",
    ActiveEngine = "ollama",
    Ollama = new OllamaSettings { BaseUrl = Option("--url") ?? "http://127.0.0.1:11434", Model = Option("--model") ?? "gemma4:e2b-voz" },
});
var ollama = new OllamaEngine(new PlainHttp(), settings, NullLogger<OllamaEngine>.Instance);
// --llama http://...: conversa pelo motor do aplicativo Android; os vetores continuam no Ollama.
// --vectors arquivo: com --server, os vetores também saem do motor do aplicativo. --part 1/2: só essa parte da bateria.
// --server exe --gguf arquivo: liga o motor como o aplicativo faz. --plain: sem o modelo de vetores, como no primeiro APK.
using var server = Option("--server") is { } exe ? new LlamaServerProcess(exe, Option("--gguf")!, FastCores.Detect()) : null;
if (server != null)
{
    await server.StartAsync(new PlainHttp());
    Console.WriteLine($"motor: {server.LoadTime.TotalSeconds:0.0}s");
}
IChatEngine engine = server != null ? new LlamaServerEngine(new PlainHttp(), settings.Current.Ollama.Model, server.BaseUrl, server.ApiKey)
    : Option("--llama") is { } llama ? new LlamaServerEngine(new PlainHttp(), settings.Current.Ollama.Model, llama) : ollama;
if (engine.Id != "ollama") settings.Current.ActiveEngine = engine.Id;

using var vectors = Option("--vectors") is { } gguf ? new LlamaServerProcess(Option("--server")!, gguf, FastCores.Detect(), ServerRole.Vectors) : null;
if (vectors != null) await vectors.StartAsync(new PlainHttp());
var embedder = vectors == null ? new LocalEmbedder(ollama, NullLogger<LocalEmbedder>.Instance, Option("--cache") is { } cache ? new VectorCache(cache, () => "embeddinggemma") : null) : new LocalEmbedder((texts, ct) => LocalEmbedder.FromServerAsync(new PlainHttp(), vectors, texts, ct), NullLogger<LocalEmbedder>.Instance);
var learner = new Learner(embedder, new MemoryLearning(), NullLogger<Learner>.Instance);
if (args.Contains("--experience")) return await ExperienceReport.RunAsync(engine, settings, embedder, Option("--arm"), Option("--set")); // --arm com | sem, --set b | c
if (Option("--actions") is { } proof) return await ActionReport.RunAsync(learner, embedder, proof, Option("--train"), args.Contains("--errors"), args);
if (args.Contains("--learner")) return await LearnerReport.RunAsync(learner);

var plain = args.Contains("--plain");
var learning = Stopwatch.StartNew();
if (!plain && !await learner.PrepareAsync()) { Console.WriteLine("Sem o modelo de vetores: baixe o embeddinggemma."); return 1; }
Console.WriteLine($"aprendizado: {learning.Elapsed.TotalSeconds:0.0}s");
var warm = Stopwatch.StartNew();
var firstTools = ToolSelector.Select(new FakeWorld().Tools, []);
var warmRequest = new ChatRequest(SystemPromptBuilder.BuildStatic(settings.Current, firstTools, engine.CurrentModel), [AgentMessage.User("ok")], firstTools.Select(t => t.Spec).ToList(), MaxTokens: 1);
await foreach (var _ in engine.StreamChatAsync(warmRequest)) { }
Console.WriteLine($"leitura inicial: {warm.Elapsed.TotalSeconds:0.0}s\n");

int passed = 0, total = 0;
var firstWord = new List<double>();
foreach (var c in Cases.All.Where(c => filter.Split(',').Any(f => c.Name.StartsWith(f, StringComparison.OrdinalIgnoreCase))).Where((_, i) => Option("--part")?.Split('/') is not [var part, var parts] || i % int.Parse(parts) == int.Parse(part) - 1))
{
    var world = new FakeWorld();
    var experience = new ExperienceMemory(embedder, new MemoryExperiences(), NullLogger<ExperienceMemory>.Instance);
    if (!plain) await experience.PrepareAsync();
    var agent = new ConversationAgent(new EngineRouter([engine], settings), new ToolRegistry(world.Tools, [], settings), world, settings, NullLogger<ConversationAgent>.Instance, plain ? null : learner, world.Rules, plain ? null : experience);
    var conversation = new Conversation(c.Name, c.Before);
    var log = new List<string>();
    var turn = new Turn("", [], false);
    var text0 = 0; // só a primeira fala chama pelo nome, como numa conversa por voz
    foreach (var said in c.Says)
    {
        var (sw, calls, asked, text, first) = (Stopwatch.StartNew(), new List<Call>(), false, "", -1.0);
        await foreach (var e in agent.RunTurnAsync(conversation, said, new ToolContext(c.Name, null), addressed: text0++ == 0))
        {
            if (first < 0 && e is AgentTextDelta or AgentApprovalRequested) first = first < 0 ? sw.Elapsed.TotalSeconds : first;
            if (e is AgentToolStarted t) calls.Add(new Call(t.Name, t.Arguments));
            if (e is AgentApprovalRequested) asked = true;
            if (e is AgentTurnCompleted d) text = d.Text;
        }
        firstWord.Add(first);
        if (c.Idle) await agent.PrefetchAsync(conversation, CancellationToken.None); // o que acontece quando ninguém fala: resume e lê adiantado
        turn = new Turn(text, calls, asked);
        log.Add($"   {first,5:0.0}s/{sw.Elapsed.TotalSeconds,5:0.0}s \"{said}\" → {string.Join(" ", calls.Select(k => $"{k.Name}{k.Args}"))}{(asked ? " [PEDIU SIM]" : "")} «{text.ReplaceLineEndings(" ")}»");
    }
    if (conversation.Summary != null) log.Add($"   resumo: {conversation.Summary}");
    if (world.Rules.Lessons.Count > 0) log.Add($"   guardou: {string.Join(" | ", world.Rules.Lessons.Select(l => $"[{l.Topic}] {l.Text}"))}");
    var problem = c.Check(turn, world) ?? Style(turn.Text) ?? (conversation.All().Any(m => m.Role == Roles.Assistant && Internal(m.Content)) ? "disse nome de função" : null);
    total++;
    if (problem == null) passed++;
    Console.WriteLine($"{(problem == null ? "OK   " : "FALHA")} {c.Name}{(problem == null ? "" : $" — {problem}")}\n{string.Join('\n', log)}");
}
firstWord.Sort();
if (total > 0) Console.WriteLine($"\n{passed}/{total} · primeira palavra: mediana {firstWord[firstWord.Count / 2]:0.0}s, pior {firstWord[^1]:0.0}s");
return passed == total ? 0 : 1;

static bool Internal(string text) => System.Text.RegularExpressions.Regex.IsMatch(text, @"\b[a-z]+_[a-z_]+|get ?weather", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

// O que vale para toda resposta: é lida em voz alta.
static string? Style(string text)
{
    if (string.IsNullOrWhiteSpace(text)) return "não respondeu";
    if (text.Contains("**") || text.Contains("\n- ") || text.Contains('#')) return "usou markdown";
    if (text.Contains("ferramenta", StringComparison.OrdinalIgnoreCase)) return "falou em ferramenta";
    if (text.Contains("conteudo_externo")) return "falou a marca interna";
    if (text.EnumerateRunes().Any(r => r.Value is >= 0x1F300 and <= 0x1FAFF or >= 0x4E00 and <= 0x9FFF)) return "usou emoji ou outro alfabeto";
    return text.Length > 420 ? $"longa demais ({text.Length} letras)" : null;
}
