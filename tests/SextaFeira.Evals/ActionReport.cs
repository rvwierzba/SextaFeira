using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Evals;

/// <summary>Fala solta virando ação: o que o código acerta sozinho e o que muda com o modelinho. --actions prova.txt --train treino.txt [--errors]</summary>
public static class ActionReport
{
    private sealed record Case(string Label, string Said, string What, string List);
    private sealed record Answer(string Label, string What, string List);

    public static async Task<int> RunAsync(Learner learner, ITextEmbedder embedder, string proof, string? train, bool errors, string[] args)
    {
        var cases = File.ReadAllLines(proof).Where(l => l.Contains(" | ") && !l.StartsWith('#')).Select(Read).ToList();
        var routes = new Dictionary<string, Route?>();
        if (await learner.PrepareAsync()) foreach (var c in cases) routes[c.Said] = await learner.RouteAsync(c.Said);
        Show("só o código", cases, c => Code(c.Said), errors);
        if (train == null) return 0;
        if (args.Contains("--cross")) return await CrossAsync(train, embedder, errors);
        var lines = File.ReadAllLines(train).Where(l => l.Contains(" | ")).ToArray();
        var texts = await embedder.EmbedAsync([.. lines.Select(l => Learner.Plain(Read(l).Said))]);
        var said = await embedder.EmbedAsync([.. cases.Select(c => Learner.Plain(c.Said))]);
        var sense = cases.Select((c, i) => (c, v: said?[i])).ToDictionary(x => x.c, x => x.v);
        var clock = Stopwatch.StartNew();
        var model = ActionModel.Train([.. lines.Select((l, i) => ActionModel.Parse(l)! with { Vector = texts?[i] })], 5);
        Console.WriteLine($"\ntreino: {clock.Elapsed.TotalSeconds:0.0}s com {lines.Length} frases");
        if (args.Contains("--bake"))
        {
            var file = Path.Combine(Path.GetDirectoryName(train)!, "acoes.bin");
            using (var to = File.Create(file)) model.Save(to);
            using var back = File.OpenRead(file);
            Console.WriteLine($"gravado: {back.Length / 1024} KB");
            model = ActionModel.Load(back);
        }
        clock.Restart();
        foreach (var c in cases) model.Guess(c.Said, sense[c]);
        Console.WriteLine($"por frase: {clock.Elapsed.TotalMilliseconds / cases.Count:0.00}ms; só a ação: {cases.Count(c => model.Guess(c.Said, sense[c]).Label == c.Label)}/{cases.Count}");
        Show("modelinho sozinho", cases, c => Small(model, c.Said, sense[c]), false);
        Show("modelinho sozinho, sem vetores", cases, c => Small(model, c.Said, null), false);
        Show("código + modelinho", cases, c => Told(Joined(c, sense[c], routes.GetValueOrDefault(c.Said))), errors);
        Show("código + modelinho, sem vetores", cases, c => Told(Joined(c, null, null)), false);

        QuickCommands.Quick? Joined(Case c, float[]? v, Route? r) => Quick(c.Said) is { } known && ActionTalk.Check(known, model.Guess(c.Said, v)) is { } better ? better
            : ActionTalk.Read(model.Guess(c.Said, v), c.Said, _ => true) is { } loose && !ActionTalk.Disagrees(r, loose) ? loose : null;
        return 0;
    }

    /// <summary>Ajustes se medem aqui, cinco vezes com um quinto do treino de fora, para a prova continuar sendo prova.</summary>
    private static async Task<int> CrossAsync(string train, ITextEmbedder embedder, bool errors)
    {
        var lines = File.ReadAllLines(train).Where(l => l.Contains(" | ")).ToArray();
        new Random(3).Shuffle(lines);
        var cases = lines.Select(Read).ToList();
        var vectors = await embedder.EmbedAsync([.. cases.Select(c => Learner.Plain(c.Said))]);
        foreach (var sense in vectors == null ? new[] { 0f } : [0.1f])
        {
            var examples = lines.Select((l, i) => ActionModel.Parse(l)! with { Vector = sense > 0 ? vectors![i] : null }).ToArray();
            var models = Enumerable.Range(0, 5).AsParallel().AsOrdered().Select(k => ActionModel.Train([.. examples.Where((_, i) => i % 5 != k)], 3, sense)).ToArray();
            var by = cases.Select((c, i) => (c, g: models[i % 5].Guess(c.Said, examples[i].Vector))).ToDictionary(x => x.c, x => x.g);
            Console.WriteLine($"\nsentido {sense} | só a ação: {by.Count(g => g.Key.Label == g.Value.Label)}/{by.Count}; dado certo com a ação certa: {by.Count(g => g.Key.Label == g.Value.Label && Same(g.Key.What, g.Value.What))}");
            foreach (var limit in new[] { 0.5f, 0.6f, 0.7f, 0.8f })
                foreach (var clear in new[] { 0f, 1f, 2f, 4f })
                Show($"≥ {limit}, folga {clear}", cases, c => Told(ActionTalk.Read(by[c], c.Said, _ => true, limit, clear)), errors && limit == 0.7f && clear == 1);
        }
        return 0;
    }

    private static Answer? Small(ActionModel model, string said, float[]? vector) => Told(ActionTalk.Read(model.Guess(said, vector), said, _ => true));

    private static Case Read(string line)
    {
        var parts = line.Split(" | ", 2);
        string Between(char a, char b) => Regex.Match(parts[1], $@"\{a}(.*?)\{b}").Groups[1].Value;
        return new(parts[0].Trim(), Regex.Replace(parts[1], @"[\[\]{}]", "").Trim(), Between('[', ']'), Between('{', '}'));
    }

    private static Answer? Code(string said) => Told(Quick(said));

    private static QuickCommands.Quick? Quick(string said)
    {
        var now = new DateTime(2026, 12, 26, 15, 0, 0);
        var quick = QuickCommands.Match(said, now) ?? Intents.Match(said, now, t => t != "gmail__send_message") ?? ConversationAgent.Search(said, _ => true);
        return quick;
    }

    private static Answer? Told(QuickCommands.Quick? quick)
    {
        if (quick?.Tool == null) return quick == null ? null : new("outra", "", "");
        var args = JsonDocument.Parse(quick.ArgumentsJson!).RootElement;
        string Arg(string name) => args.TryGetProperty(name, out var v) ? v.ToString() : "";
        return quick.Tool switch
        {
            "play_music" => new("tocar", Arg("query"), ""),
            "open_on_computer" => new("abrir", Regex.Replace(Arg("what"), "^site ", ""), ""),
            "web_search" => new("pesquisar", Arg("query"), ""),
            "get_weather" => new("clima", Arg("city"), ""),
            "manage_list" when Arg("action") == "add" => new("lista", Arg("items"), Arg("list")),
            "media_control" => new(Arg("action") switch { "play_pause" => "pausar", "next" => "proxima", "previous" => "anterior", "volume_up" => "volume_mais", _ => "volume_menos" }, "", ""),
            _ => new("outra", "", ""),
        };
    }

    private static bool Same(string a, string b)
    {
        static string Core(string s) => Regex.Replace(Regex.Replace(WakeWord.Normalize(s.Replace(';', ' ')), @"\b(?:o|a|os|as|e|um|uma|do|da|de|no|na)\b", " "), @"\s+", " ").Trim();
        return Core(a) == Core(b);
    }

    private static void Show(string name, List<Case> cases, Func<Case, Answer?> answer, bool errors)
    {
        int right = 0, action = 0, wrong = 0, passed = 0, quiet = 0;
        var lines = new List<string>();
        var none = cases.Count(c => c.Label == ActionModel.None);
        foreach (var c in cases)
        {
            var a = answer(c);
            if (a?.Label == "pausar" && c is { Label: "tocar", What: "" }) a = a with { Label = "tocar" }; // "põe um som aí": o play continua o que estava tocando
            if (c.Label == ActionModel.None)
            {
                if (a == null || a.Label == "outra") { quiet++; continue; }
            }
            else if (a == null) { passed++; continue; }
            else if (a.Label == c.Label)
            {
                action++;
                if (Same(a.What, c.What) && (c.List == "" || Same(a.List, c.List))) { right++; continue; }
            }
            wrong++;
            lines.Add($"   {c.Label} [{c.What}]{{{c.List}}} -> {a!.Label} [{a.What}]{{{a.List}}}   {c.Said}");
        }
        Console.WriteLine($"{name}: resolve certo {right}/{cases.Count - none} (ação {action}) | passa ao Gemma {passed} | faz errado {wrong} | quieto no que não é pedido {quiet}/{none}");
        if (errors) lines.ForEach(Console.WriteLine);
    }
}
