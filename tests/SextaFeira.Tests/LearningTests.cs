using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;
using Xunit;

namespace SextaFeira.Tests;

public class WrittenCallsTests
{
    private static readonly string[] Names = ["get_weather", "manage_list", "gmail__search_threads", "remember", "web_search"];

    private static (string Text, WrittenCalls Filter) Run(string text, int size)
    {
        var f = new WrittenCalls(Names);
        var shown = string.Concat(text.Chunk(size).Select(c => f.Push(new string(c)))) + f.Flush();
        return (shown.Trim(), f);
    }

    [Theory]
    [InlineData("O calor tá forte aí.\n\nget_weather{}", "O calor tá forte aí.", "get_weather", "{}")]
    [InlineData("get_weather{city:\"Curitiba\"}", "", "get_weather", "{\"city\":\"Curitiba\"}")]
    [InlineData("get_weather{city:<|\"|>Curitiba<|\"|>}", "", "get_weather", "{\"city\":\"Curitiba\"}")]
    [InlineData("web_search(query=\"dólar hoje\")", "", "web_search", "{\"query\":\"dólar hoje\"}")]
    [InlineData("call:get_weather{}", "", "get_weather", "{}")]
    [InlineData("Get Weather", "", "get_weather", null)]
    [InlineData("manage_list clear  manage_list clear", "", "manage_list", null)]
    [InlineData("Já vejo. check_clima{\"a\":1} Pronto.", "Já vejo.  Pronto.", null, null)]
    public void Nome_interno_nunca_aparece_em_qualquer_corte(string said, string shown, string? name, string? args)
    {
        foreach (var size in new[] { 1, 3, 7, 500 })
        {
            var (text, f) = Run(said, size);
            Assert.Equal(shown, text);
            Assert.True(f.Dropped);
            Assert.Equal(name, f.Found.FirstOrDefault()?.Name);
            Assert.Equal(args, f.Found.FirstOrDefault()?.ArgumentsJson);
        }
    }

    [Theory]
    [InlineData("Remédio às 8. Me relembra de onde paramos? E tem mais: foi ótimo.")]
    [InlineData("O e-mail é joao_silva@exemplo.com, no arquivo meu_texto.txt.")]
    [InlineData("Weber foi um sociólogo (alemão).")]
    public void Fala_normal_passa_inteira(string said)
    {
        foreach (var size in new[] { 1, 4, 500 }) Assert.Equal(said, Run(said, size).Text);
    }

    [Fact]
    public void Conversa_antiga_volta_limpa()
    {
        var c = new Conversation("x", [AgentMessage.User("oi"), AgentMessage.Assistant("O calor tá forte aí.\n\nget_weather{}"), AgentMessage.User("hã?"), AgentMessage.Assistant("get_weather{}"), AgentMessage.User("e aí?")]);
        Assert.DoesNotContain(c.All(), m => m.Content.Contains("get_weather"));
        Assert.Equal(["oi", "O calor tá forte aí.", "hã?", "e aí?"], c.Snapshot(16).Select(m => m.Content));
    }
}

public class LearnerTests
{
    /// <summary>Vetor por palavras: frases com palavras em comum ficam próximas. Basta para testar as regras sem o modelo.</summary>
    internal sealed class Words : ITextEmbedder
    {
        public bool Off { get; set; }
        public Task<IReadOnlyList<float[]>?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>?>(Off ? null : texts.Select(One).ToList());
        private static float[] One(string text)
        {
            var v = new float[512];
            foreach (var w in WakeWord.Normalize(text).Split(' ')) v[w.Aggregate(17u, (h, c) => h * 31 + c) % 512] += 1;
            var n = MathF.Sqrt(v.Sum(x => x * x));
            return v.Select(x => x / n).ToArray();
        }
    }

    private sealed class Store : ILearningStore
    {
        public List<LearnedExample> Saved { get; set; } = [];
        public IReadOnlyList<LearnedExample> Load() => Saved;
        public void Save(IReadOnlyList<LearnedExample> examples) => Saved = [.. examples];
    }

    private static async Task<(Learner, Store)> ReadyAsync(Store? store = null)
    {
        store ??= new Store();
        var l = new Learner(new Words(), store, NullLogger<Learner>.Instance);
        Assert.True(await l.PrepareAsync());
        return (l, store);
    }

    private static async Task SayAsync(Learner l, string text, string? served = null)
    {
        var route = (await l.RouteAsync(text))!;
        l.Heard(route);
        if (served != null) l.Served(text, route, served, certain: true);
    }

    [Fact]
    public async Task Pedido_atendido_vira_exemplo_e_sobrevive_ao_reinicio()
    {
        var (l, store) = await ReadyAsync();
        await SayAsync(l, "rancho bodega pinga torresmo", "lista");
        Assert.False(l.HasNews); // só depois da próxima fala se sabe se deu certo
        await SayAsync(l, "beleza meu consagrado");
        Assert.Equal(1, await l.RetrainAsync());
        Assert.Equal("lista", (await l.RouteAsync("bodega pinga torresmo"))!.Topic);
        var (again, _) = await ReadyAsync(store);
        Assert.Equal("lista", (await again.RouteAsync("bodega pinga torresmo"))!.Topic);
    }

    [Fact]
    public async Task Reclamacao_descarta_o_exemplo_e_a_explicacao_ensina_o_certo()
    {
        var (l, store) = await ReadyAsync();
        await SayAsync(l, "xepa quitute rango", "email");
        await SayAsync(l, "não era isso que eu queria");
        await SayAsync(l, "xepa quitute rango lista", "lista");
        await SayAsync(l, "beleza meu consagrado");
        await l.RetrainAsync();
        Assert.DoesNotContain(store.Saved, e => e.Topic == "email");
        Assert.Contains(store.Saved, e => e is { Text: "xepa quitute rango", Topic: "lista" });
    }

    [Fact]
    public async Task Repetir_o_pedido_nao_conta_como_acerto()
    {
        var (l, _) = await ReadyAsync();
        await SayAsync(l, "xepa quitute rango", "email");
        await SayAsync(l, "xepa quitute rango");
        Assert.False(l.HasNews);
    }

    [Fact]
    public async Task Exemplo_que_piora_a_prova_fica_de_fora()
    {
        var (l, store) = await ReadyAsync();
        var before = l.Proof().Count(p => p.Said[0].Label == p.Label);
        // Ensina errado as próprias frases da prova.
        foreach (var s in Learner.Seed().Where(s => s.Proof && s.Label == "clima")) await SayAsync(l, s.Text, "conta");
        await SayAsync(l, "beleza meu consagrado");
        await l.RetrainAsync();
        Assert.True(l.Proof().Count(p => p.Said[0].Label == p.Label) >= before - 1);
    }

    [Fact]
    public async Task Sem_o_modelo_de_vetores_ela_segue_sem_aprender()
    {
        var l = new Learner(new Words { Off = true }, new Store(), NullLogger<Learner>.Instance);
        Assert.False(await l.PrepareAsync());
        Assert.Null(await l.RouteAsync("vai chover hoje?"));
    }

    [Fact]
    public void Senha_nao_vai_para_o_arquivo_de_exemplos()
    {
        var path = Path.GetTempFileName();
        File.Delete(path);
        new FileLearningStore(path).Save([new("minha senha é 9090", "memoria", 1, DateTime.UtcNow), new("vai chover?", "clima", 1, DateTime.UtcNow)]);
        Assert.Equal("vai chover?", Assert.Single(new FileLearningStore(path).Load()).Text);
    }
}

public class HouseRulesTests
{
    private static JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);
    private static FunctionTool Tool(string name) => new("builtin", name, "", FunctionTool.NoParams, (_, _, _) => Task.FromResult("feito"));

    [Theory]
    [InlineData("nunca mexa na pasta Meus Contratos", "docs/meus contratos/a.txt", true)]
    [InlineData("nunca mexa na pasta foto", "docs/fotografia/a.txt", false)]
    [InlineData("jamais mexa no arquivo senhas.txt", "C:\\Users\\Ana\\Senhas.txt", true)]
    [InlineData("nunca abra o site globo.com", "https://g1.globo.com/economia", true)]
    [InlineData("nunca abra o site globo.com", "https://globoplay.com", false)]
    public void Proibicao_de_pasta_arquivo_e_site_vale_para_qualquer_ferramenta(string said, string path, bool blocked) =>
        Assert.Equal(blocked, HouseRules.Blocks([HouseRules.Read(said, null)!], Tool("code_write_file"), Args(new { path })) != null);

    [Fact]
    public void Proibir_um_assunto_bloqueia_so_as_ferramentas_dele()
    {
        var ban = HouseRules.Read("nunca leia meus e-mails", "email")!;
        Assert.NotNull(HouseRules.Blocks([ban], Tool("gmail__search_threads"), Args(new { query = "x" })));
        Assert.Null(HouseRules.Blocks([ban], Tool("get_weather"), Args(new { })));
    }

    [Fact]
    public void Desfazer_tudo_tambem_mexe_na_pasta_proibida() =>
        Assert.NotNull(HouseRules.Blocks([HouseRules.Read("nunca mexa na pasta tests", null)!], Tool("code_revert"), Args(new { })));

    [Fact]
    public void Proibicao_vaga_nao_vira_regra() => Assert.Null(HouseRules.Read("nunca faça aquilo", null));

    [Fact]
    public void Regras_sobrevivem_ao_reinicio_e_podem_ser_desfeitas()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "rules.json");
        var store = new HouseRulesStore(path);
        store.Add(HouseRules.Read("nunca leia meus e-mails", "email")!);
        store.Add(new Lesson("a", "fala mais curto", "", DateTime.UtcNow));
        var again = new HouseRulesStore(path);
        Assert.Single(again.Bans);
        Assert.Contains("fala mais curto", HouseRules.Remind(again, [AgentMessage.User("oi")])[0].Content);
        Assert.True(again.Remove(again.Bans[0].Id));
        Assert.Empty(new HouseRulesStore(path).Bans);
    }

    [Theory]
    [InlineData("Pesquisa sobre a história do samba e me avisa quando terminar.", "a história do samba")]
    [InlineData("enquanto a gente conversa, procura um hotel em Gramado", "um hotel em Gramado")]
    [InlineData("vai pesquisando aí em segundo plano as notícias de tecnologia", "as notícias de tecnologia")]
    [InlineData("não precisa ser agora, mas pesquisa a origem do café e depois me conta", "a origem do café")]
    public void Separa_o_que_pesquisar(string said, string query) => Assert.Equal(query, ConversationAgent.Query(said));
}

public class SummaryTests
{
    private static Conversation Long(int turns) => new("x", Enumerable.Range(0, turns).SelectMany(i => new[] { AgentMessage.User($"fala {i}"), AgentMessage.Assistant($"resposta {i}") }));

    [Fact]
    public void O_que_sai_da_janela_entra_resumido_uma_vez_so()
    {
        var c = Long(9);
        var (leaving, upTo) = c.ToSummarize(16);
        Assert.Equal(8, leaving.Count);
        c.SetSummary("o cachorro se chama Thor", upTo);
        c.Add(AgentMessage.User("e aí?"));
        Assert.Contains("Thor", c.Snapshot(16)[0].Content);
        Assert.EndsWith("fala 4", c.Snapshot(16)[0].Content);
        Assert.DoesNotContain(c.All(), m => m.Content.Contains("Thor")); // a fala guardada não muda
    }

    [Fact]
    public void Conversa_curta_nao_precisa_de_resumo() => Assert.Empty(Long(5).ToSummarize(16).Messages);

    [Fact]
    public void Resumo_e_salvo_com_a_conversa()
    {
        var store = new FileConversationStore(NullLogger<FileConversationStore>.Instance, Directory.CreateTempSubdirectory().FullName);
        var c = Long(9);
        c.SetSummary("gosta de samba", 12);
        store.Save(c);
        Assert.Equal(("gosta de samba", 12), (store.Load("x")!.Summary, store.Load("x")!.SummarizedUpTo));
    }

    [Fact]
    public void Pesquisa_na_fila_sobrevive_ao_reinicio_e_tem_limite()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "tasks.json");
        var tasks = new BackgroundTaskStore(path);
        for (var i = 0; i < BackgroundTaskStore.Max; i++) Assert.True(tasks.Add($"assunto {i}", null));
        Assert.False(tasks.Add("mais um", null));
        Assert.Equal(BackgroundTaskStore.Max, new BackgroundTaskStore(path).List().Count);
    }
}

/// <summary>O agente inteiro, com um modelo que faz de tudo para errar.</summary>
public class LearningAgentTests
{
    private readonly List<string> _ran = [];
    private readonly List<ChatRequest> _asked = [];
    private readonly List<AgentMessage> _before = [];
    private readonly HouseRulesStore _rules = new(Path.Combine(Directory.CreateTempSubdirectory().FullName, "rules.json"));

    private sealed class Scripted(Queue<ChatEvent[]> rounds, List<ChatRequest> asked) : IChatEngine
    {
        public string Id => "ollama";
        public string DisplayName => Id;
        public bool IsLocal => true;
        public string CurrentModel => "m";
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "ok"));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            asked.Add(request);
            await Task.Yield();
            foreach (var e in rounds.Count > 0 ? rounds.Dequeue() : [new TextDelta("Pronto, está feito.")]) yield return e;
        }
    }

    private sealed class NoMemory : IMemoryStore
    {
        public Task<MemoryItem> SaveAsync(string text, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MemoryItem>> SearchAsync(string query, int limit = 5, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryItem>>([]);
        public Task<IReadOnlyList<MemoryItem>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryItem>>([]);
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(false);
    }

    internal sealed class Settings : ISettingsStore
    {
        public AssistantSettings Current { get; } = new() { ActiveEngine = "ollama" };
        public event Action<AssistantSettings>? Changed { add { } remove { } }
        public Task SaveAsync(AssistantSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    private readonly List<AgentShow> _shown = [];
    private Task<string> SayAsync(string said, Learner? learner, params ChatEvent[][] rounds) => SayAsync(said, learner, false, rounds);

    private async Task<string> SayAsync(string said, Learner? learner, bool interrupted, params ChatEvent[][] rounds)
    {
        using var stop = new CancellationTokenSource();
        ITool Tool(string name) => new FunctionTool("builtin", name, "", FunctionTool.NoParams, (_, _, _) => { _ran.Add(name); return Task.FromResult("24 graus"); });
        var settings = new Settings();
        var agent = new ConversationAgent(new EngineRouter([new Scripted(new(rounds), _asked)], settings), new ToolRegistry([Tool("get_weather"), Tool("manage_list"), Tool("web_search"), Tool("background_search"), new FunctionTool("mcp:gmail", "gmail__search_threads", "", FunctionTool.NoParams, (_, _, _) => Task.FromResult("Marina: reunião")) { ReturnsExternalContent = true, Harmless = true }], [], settings),
            new NoMemory(), settings, NullLogger<ConversationAgent>.Instance, learner, _rules);
        var spoken = "";
        await foreach (var e in agent.RunTurnAsync(new Conversation("c", _before), said, new ToolContext("d", null), ct: stop.Token))
        {
            if (e is AgentSentence s) spoken += s.Text + " ";
            if (e is AgentShow page) _shown.Add(page);
            if (interrupted && e is AgentTextDelta) stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        }
        return spoken.Trim();
    }

    private static async Task<Learner> LearnerAsync()
    {
        var l = new Learner(new LearnerTests.Words(), new FileLearningStore(Path.GetTempFileName()), NullLogger<Learner>.Instance);
        await l.PrepareAsync();
        return l;
    }

    [Fact]
    public async Task Chamada_escrita_e_executada_e_nao_falada()
    {
        var spoken = await SayAsync("me conta a situação do clima lá em casa agora", null, [new TextDelta("get_"), new TextDelta("weather{}")], [new TextDelta("Faz 24 graus.")]);
        Assert.Equal(["get_weather"], _ran);
        Assert.Equal("Faz vinte e quatro graus.", spoken);
    }

    [Fact]
    public async Task Dizer_que_fez_sem_ter_feito_nao_e_falado_e_vira_pedido_de_verdade()
    {
        var spoken = await SayAsync("põe um pão naquela lista minha", null, [new TextDelta("Entendido. "), new TextDelta("Coloquei o pão na lista.")],
            [new ToolCallsRequested([new ToolCall("1", "manage_list", "{}")])], [new TextDelta("O pão está na lista.")]);
        Assert.Equal(["manage_list"], _ran);
        Assert.DoesNotContain("Coloquei", spoken);
    }

    [Fact]
    public async Task Cobrada_por_anunciar_tambem_nao_pode_dizer_que_fez()
    {
        var spoken = await SayAsync("põe um pão naquela lista minha", null, [new TextDelta("Vou colocar o pão na lista.")], [new TextDelta("Coloquei o pão na lista.")],
            [new ToolCallsRequested([new ToolCall("1", "manage_list", "{}")])], [new TextDelta("O pão está na lista.")]);
        Assert.Equal(["manage_list"], _ran);
        Assert.DoesNotContain("Coloquei", spoken);
    }

    [Fact]
    public async Task Insistindo_na_mentira_ela_admite_que_nao_conseguiu()
    {
        var spoken = await SayAsync("põe um pão naquela lista minha", null, [new TextDelta("Coloquei o pão na lista.")], [new TextDelta("Pronto, coloquei o pão na lista!")]);
        Assert.Empty(_ran);
        Assert.StartsWith("Não consegui fazer isso.", spoken);
    }

    // As três primeiras são falas reais de 22/12/2026: viravam pesquisa em segundo plano da própria pergunta.
    [Theory]
    [InlineData("Você consegue fazer pesquisa no Google, por exemplo.", "Consigo, sim. O que você quer que eu procure?")]
    [InlineData("Cara, eu fiz uma pergunta simples para você. Eu quero saber se, se eu te pedir para pesquisar alguma coisa, você consegue pesquisar no Google.", "Consigo, sim. O que você quer que eu procure?")]
    [InlineData("O que é ferramenta isso? Eu perguntei se você consegue pesquisar no Google alguma coisa para mim.", "Consigo, sim. O que você quer que eu procure?")]
    [InlineData("você sabe tocar música?", "Consigo, sim. O que você quer ouvir?")]
    [InlineData("você consegue mandar e-mail?", "Ainda não. Por enquanto eu só leio os seus e-mails.")]
    [InlineData("você consegue pesquisar o preço do dólar?", null)]
    [InlineData("você sabe quem descobriu o Brasil?", null)]
    [InlineData("pesquisa no Google o preço do dólar", null)]
    public void Pergunta_sobre_o_que_ela_sabe_fazer_e_respondida_na_hora(string said, string? answer) => Assert.Equal(answer, Abilities.Answer(said, _ => said.Contains("mandar") is false || _ != "gmail__send"));

    [Theory]
    [InlineData("Eu faço isso através da ferramenta web_search.", "Eu faço isso através da ferramenta certa.")]
    public void Nome_interno_nao_deixa_frase_quebrada(string written, string spoken)
    {
        var w = new WrittenCalls(["web_search"]);
        Assert.Equal(spoken, w.Push(written) + w.Flush());
    }

    [Theory]
    [InlineData("Coloquei o pão na lista.", true)]
    [InlineData("Entendido, Ana. Já anotei para você.", true)]
    [InlineData("Pronto! Enviei o e-mail.", true)]
    [InlineData("Entendi. Que dia puxado!", false)]
    [InlineData("Colocar pão na lista é fácil.", false)]
    public void Reconhece_quando_diz_que_fez(string reply, bool done) => Assert.Equal(done, Claims.Done(reply));

    [Theory]
    [InlineData("pesquisa o preço do bitcoin", "o preço do bitcoin")]
    [InlineData("Pesquisa as ações da Petrobras.", "as ações da Petrobras")]
    [InlineData("pesquisa sobre o samba e me avisa", null)]
    [InlineData("pesquisa sobre o samba e cria um documento", null)]
    [InlineData("pesquisa nos meus e-mails a fatura", null)]
    [InlineData("a pesquisa saiu hoje", null)]
    // Falas reais de 22/12/2026.
    [InlineData("Pesquisa o site Baixa aqui.", "o site Baixaki")]
    [InlineData("Pesquisa o site do Baixa King no Google", "o site do Baixaki")]
    [InlineData("Pesquisa o site do Baixaqui no Google", "o site do Baixaki")]
    [InlineData("Tá, deixa eu pesquisa para mim o site do baixo aqui no Google.", "o site do Baixaki")]
    [InlineData("procura no Google um hotel em Gramado", "um hotel em Gramado")]
    [InlineData("procura a minha chave", null)]
    public void Pesquisa_clara_sai_sem_esperar_o_modelo(string said, string? query) =>
        Assert.Equal(query, ConversationAgent.Search(said, _ => true)?.ArgumentsJson is { } args ? System.Text.Json.JsonDocument.Parse(args).RootElement.GetProperty("query").GetString() : null);

    [Fact]
    public async Task Mandou_pesquisar_o_Google_abre_com_a_fala_da_pessoa_e_ela_conta_o_que_achou()
    {
        var spoken = await SayAsync("pesquisa o preço do café & leite no Google", null, [new TextDelta("Subiu dois por cento.")]);
        Assert.Equal(["web_search"], _ran);
        Assert.Equal("https://www.google.com/search?q=o%20pre%C3%A7o%20do%20caf%C3%A9%20%26%20leite", Assert.Single(_shown).Url);
        Assert.EndsWith("Subiu dois por cento.", spoken);
    }

    [Fact]
    public async Task Busca_que_o_modelo_decide_fazer_nao_abre_pagina()
    {
        await SayAsync("me conta a situação do dólar", null, [new ToolCallsRequested([new ToolCall("1", "web_search", """{"query":"dólar"}""")])], [new TextDelta("Subiu.")]);
        Assert.Equal(["web_search"], _ran);
        Assert.Empty(_shown);
    }

    [Fact]
    public async Task Clima_inventado_nao_e_falado_e_o_codigo_consulta()
    {
        var spoken = await SayAsync("preciso levar guarda-chuva?", await LearnerAsync(), [new TextDelta("Agora fazem 35 graus. Aproveite o sol!")], [new TextDelta("Faz 24 graus.")]);
        Assert.Equal(["get_weather"], _ran);
        Assert.Equal("Faz vinte e quatro graus.", spoken);
    }

    [Fact]
    public async Task Orientacao_so_e_guardada_quando_a_fala_termina()
    {
        var learner = await LearnerAsync();
        await SayAsync("fala mais curto comigo", learner, [new TextDelta("Fechado, vou resumir.")]);
        Assert.Equal("fala mais curto comigo", Assert.Single(_rules.Lessons).Text);
        // Interrompida antes do fim (a pessoa continuou a frase): não guarda o pedaço.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SayAsync("não me chama de senhor", learner, true));
        Assert.Single(_rules.Lessons);
    }

    [Theory]
    [InlineData("Não sei.", true)]
    [InlineData("Quem inventou foi Santos Dumont.", false)]
    public async Task So_pesquisa_quando_ia_desistir(string answer, bool searches)
    {
        await SayAsync(Learner.Seed().First(s => s.Label == "pesquisa" && !s.Proof).Text, await LearnerAsync(), [new TextDelta(answer)]);
        Assert.Equal(searches ? ["web_search"] : [], _ran);
    }

    [Fact]
    public async Task Continuacao_de_pesquisa_nao_desiste_sem_procurar()
    {
        var search = new ToolCall("1", "web_search", "{}");
        _before.AddRange([AgentMessage.User("quem escreveu Dom Casmurro?"), AgentMessage.Assistant("", [search]), AgentMessage.ToolResult(search, "Machado de Assis"), AgentMessage.Assistant("Machado de Assis.")]);
        var spoken = await SayAsync("e em que cidade ele nasceu?", null, [new TextDelta("Não sei.")], [new TextDelta("No Rio de Janeiro.")]);
        Assert.Equal(["web_search"], _ran);
        Assert.Contains("Dom Casmurro e em que cidade ele nasceu", _asked[^1].Messages.Last(m => m.ToolCalls != null).ToolCalls![0].ArgumentsJson);
        Assert.EndsWith("No Rio de Janeiro.", spoken);
    }

    [Fact]
    public async Task Pesquisa_para_depois_e_aprendida_como_para_depois()
    {
        var store = new FileLearningStore(Path.Combine(Directory.CreateTempSubdirectory().FullName, "l.json"));
        var learner = new Learner(new LearnerTests.Words(), store, NullLogger<Learner>.Instance);
        await learner.PrepareAsync();
        await SayAsync("pesquisa sobre carros antigos e me avisa quando terminar", learner);
        Assert.Equal(["background_search"], _ran);
        learner.Heard((await learner.RouteAsync("valeu, muito obrigado"))!);
        await learner.RetrainAsync();
        Assert.Equal(Topics.Later, Assert.Single(store.Load()).Topic);
    }

    [Fact]
    public async Task Orientacao_do_assunto_vai_junto_do_resultado_fora_do_texto_de_terceiros()
    {
        _rules.Add(new Lesson("a", "fala só quem mandou", "email", DateTime.UtcNow));
        await SayAsync("me conta a situação da minha caixa de correio", null, [new ToolCallsRequested([new ToolCall("1", "gmail__search_threads", "{}")])]);
        var result = _asked[^1].Messages.Last(m => m.Role == Roles.Tool).Content;
        Assert.Contains("fala só quem mandou", result[ExternalContent.Wrap("Marina: reunião").Length..]);
        Assert.StartsWith(ExternalContent.Wrap("Marina: reunião"), result);
    }

    [Fact]
    public async Task Ferramenta_proibida_nao_roda_mesmo_que_o_modelo_chame()
    {
        _rules.Add(new Ban("a", "consultar o clima", ["get_weather"], null));
        var spoken = await SayAsync("me conta a situação do clima lá em casa agora", null, [new ToolCallsRequested([new ToolCall("1", "get_weather", "{}")])]);
        Assert.Empty(_ran);
        Assert.Contains("proibiu", spoken);
    }

    [Fact]
    public async Task O_modelo_nao_consegue_liberar_uma_proibicao()
    {
        _rules.Add(new Ban("a", "consultar o clima", ["get_weather"], null));
        await SayAsync("me conta a situação do clima lá em casa agora", null, [new ToolCallsRequested([new ToolCall("1", "allow", "{\"id\":\"a\"}")])]);
        Assert.Single(_rules.Bans);
    }
}

public class CodeGuardTests
{
    [Theory]
    [InlineData("src/SextaFeira.Application/Agent/Approval.cs", true, false)]
    [InlineData("src/SextaFeira.Application/Agent/Approval.cs", false, true)]
    [InlineData(".env", false, false)]
    [InlineData("README.md", true, true)]
    public void Ela_nao_mexe_nas_proprias_protecoes(string path, bool write, bool allowed)
    {
        var tools = new CodeTools(new LearningAgentTests.Settings(), null!, Directory.CreateTempSubdirectory().FullName);
        if (allowed) Assert.NotNull(tools.Resolve(path, write));
        else Assert.Throws<UnauthorizedAccessException>(() => tools.Resolve(path, write));
    }
}
