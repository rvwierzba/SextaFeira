// Bateria de avaliação do modelo local: agente, prompt, guias e definições de ferramentas reais; resultados de mentira.
// Uso: dotnet run --project tests/SextaFeira.Evals -- [filtro] [--url http://127.0.0.1:11434] [--model qwen3.5:2b-q4_K_M]
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Evals;
using SextaFeira.Infrastructure.Engines;

// Igual ao Docker, e para nenhuma ferramenta abrir o navegador de verdade.
Environment.SetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER", "true");
Console.OutputEncoding = System.Text.Encoding.UTF8;
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var filter = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "";

var settings = new FixedSettings(new AssistantSettings
{
    UserName = "Ana",
    ActiveEngine = "ollama",
    Ollama = new OllamaSettings { BaseUrl = Option("--url") ?? "http://127.0.0.1:11434", Model = Option("--model") ?? "qwen3.5:2b-q4_K_M" },
});
var engine = new OllamaEngine(new PlainHttp(), settings, NullLogger<OllamaEngine>.Instance);

var warm = Stopwatch.StartNew();
var firstTools = ToolSelector.Select(new FakeWorld().Tools, []);
var warmRequest = new ChatRequest(SystemPromptBuilder.BuildStatic(settings.Current, firstTools, engine.CurrentModel), [AgentMessage.User("ok")], firstTools.Select(t => t.Spec).ToList(), MaxTokens: 1);
await foreach (var _ in engine.StreamChatAsync(warmRequest)) { }
Console.WriteLine($"leitura inicial: {warm.Elapsed.TotalSeconds:0.0}s\n");

int passed = 0, total = 0;
var firstWord = new List<double>();
foreach (var c in Cases.All.Where(c => filter.Split(',').Any(f => c.Name.StartsWith(f, StringComparison.OrdinalIgnoreCase))))
{
    var world = new FakeWorld();
    var agent = new ConversationAgent(new EngineRouter([engine], settings), new ToolRegistry(world.Tools, [], settings), world, settings, NullLogger<ConversationAgent>.Instance);
    var conversation = new Conversation(c.Name);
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
        turn = new Turn(text, calls, asked);
        log.Add($"   {first,5:0.0}s/{sw.Elapsed.TotalSeconds,5:0.0}s \"{said}\" → {string.Join(" ", calls.Select(k => $"{k.Name}{k.Args}"))}{(asked ? " [PEDIU SIM]" : "")} «{text.ReplaceLineEndings(" ")}»");
    }
    var problem = c.Check(turn, world) ?? Style(turn.Text);
    total++;
    if (problem == null) passed++;
    Console.WriteLine($"{(problem == null ? "OK   " : "FALHA")} {c.Name}{(problem == null ? "" : $" — {problem}")}\n{string.Join('\n', log)}");
}
firstWord.Sort();
if (total > 0) Console.WriteLine($"\n{passed}/{total} · primeira palavra: mediana {firstWord[firstWord.Count / 2]:0.0}s, pior {firstWord[^1]:0.0}s");
return passed == total ? 0 : 1;

// O que vale para toda resposta: é lida em voz alta.
static string? Style(string text)
{
    if (string.IsNullOrWhiteSpace(text)) return "não respondeu";
    if (text.Contains("**") || text.Contains("\n- ") || text.Contains('#')) return "usou markdown";
    if (text.Contains("conteudo_externo")) return "falou a marca interna";
    if (text.EnumerateRunes().Any(r => r.Value is >= 0x1F300 and <= 0x1FAFF or >= 0x4E00 and <= 0x9FFF)) return "usou emoji ou outro alfabeto";
    return text.Length > 420 ? $"longa demais ({text.Length} letras)" : null;
}
