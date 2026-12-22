using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using Xunit;

namespace SextaFeira.Tests;

public class SentenceSplitterTests
{
    [Fact]
    public void Emite_frases_assim_que_terminam()
    {
        var s = new SentenceSplitter();
        var out1 = s.Push("Oi, Rafael. Tudo ").ToList();
        Assert.Equal(["Oi, Rafael."], out1);
        var out2 = s.Push("certo por aqui! E com você?").ToList();
        Assert.Equal(["Tudo certo por aqui!"], out2);
        Assert.Equal("E com você?", s.Flush());
    }

    [Fact]
    public void Abertura_longa_comeca_a_ser_falada_na_primeira_virgula()
    {
        var s = new SentenceSplitter();
        Assert.Equal(["Já em São Paulo,"], s.Push("Já em São Paulo, amanhã o dia promete ser de tempestade, com muita ").ToList());
        Assert.Equal(["amanhã o dia promete ser de tempestade, com muita chuva."], s.Push("chuva. ").ToList()); // só a abertura
        Assert.Equal(["Estou ouvindo sim, perfeitamente."], new SentenceSplitter().Push("Estou ouvindo sim, perfeitamente. ").ToList());
    }

    [Fact]
    public void Nao_corta_numeros_decimais_nem_abreviacoes()
    {
        var s = new SentenceSplitter();
        var sentences = s.Push("A versão 3.5 saiu ontem. Falei com o Dr. Silva hoje. ").ToList();
        Assert.Equal(["A versão 3.5 saiu ontem.", "Falei com o Dr. Silva hoje."], sentences);
    }

    [Fact]
    public void Limpa_markdown_para_fala()
    {
        Assert.Equal("Importante: compre leite", SpeechText.Clean("**Importante:** compre leite"));
        Assert.Equal("Veja o link", SpeechText.Clean("Veja https://exemplo.com"));
    }

    [Theory]
    [InlineData("São 22h08.", "São vinte e duas e oito.")]
    [InlineData("Às 8h e às 14:30.", "Às oito horas e às quatorze e trinta.")]
    [InlineData("Fecha em R$ 5,42, alta de 0,3%.", "Fecha em cinco reais e quarenta e dois centavos, alta de zero vírgula três por cento.")]
    [InlineData("R$ 1.842,10", "mil oitocentos e quarenta e dois reais e dez centavos")]
    [InlineData("R$ 2 milhões", "dois milhões de reais")]
    [InlineData("Máxima de 31°C.", "Máxima de trinta e um graus.")]
    [InlineData("Dia 21/12/2026, 2 reuniões e 2 dias.", "Dia vinte e um de dezembro de dois mil e vinte e seis, duas reuniões e dois dias.")]
    [InlineData("Tem 200 pessoas no 3º andar.", "Tem duzentas pessoas no terceiro andar.")]
    [InlineData("O F1, o MP3 e o Qwen 3.5.", "O F1, o MP3 e o Qwen 3.5.")]
    [InlineData("Use 1/2 xícara.", "Use meia xícara.")]
    [InlineData("Nota 8/10, em 5/3.", "Nota oito de dez, em cinco de março.")]
    [InlineData("2 mensagens, 2 vezes, 1 reunião e 2 cartões.", "duas mensagens, duas vezes, uma reunião e dois cartões.")]
    [InlineData("2 milhões de pessoas", "dois milhões de pessoas")]
    [InlineData("Código 0412.", "Código zero quatro um dois.")]
    public void Fala_numeros_por_extenso(string written, string spoken) => Assert.Equal(spoken, SpeechText.Clean(written));

    [Theory]
    [InlineData("200*15/100", "30")]
    [InlineData("15% * 200", "30")]
    [InlineData("(2+3)*-4^2", "-80")]
    [InlineData("1.234,50 + 1", "1.235,5")]
    [InlineData("10/3", "3,3333")]
    [InlineData("1.500*2", "3.000")]
    [InlineData("0.125*2", "0,25")]
    public void Faz_contas(string expression, string result) => Assert.Equal(result, SextaFeira.Infrastructure.Tools.Calculator.Evaluate(expression));

    [Theory]
    [InlineData("1/0")]
    [InlineData("2+")]
    [InlineData("System.IO")]
    public void Recusa_conta_invalida(string expression) => Assert.Throws<ArgumentException>(() => SextaFeira.Infrastructure.Tools.Calculator.Evaluate(expression));

    [Theory]
    [InlineData("Sexta-feira, que horas são?", "São 22h08.")]
    [InlineData("que dia é hoje?", "Hoje é segunda-feira, 21 de dezembro.")]
    [InlineData("que horas são em Tóquio?", null)]
    [InlineData("que horas é a reunião?", null)]
    public void Hora_e_data_sem_modelo(string said, string? reply) => Assert.Equal(reply, QuickCommands.Match(said, new DateTime(2026, 12, 21, 22, 8, 0))?.Reply);

    [Theory]
    [InlineData("Quais lembretes eu tenho?", true)]
    [InlineData("me mostra meus lembretes", true)]
    [InlineData("quais lembretes você acha importantes?", false)]
    public void Lembretes_vem_da_lista_e_nao_da_cabeca_do_modelo(string said, bool listed) => Assert.Equal(listed ? "list_reminders" : null, QuickCommands.Match(said, DateTime.Now)?.Tool);

    [Theory]
    [InlineData("coloca um timer de dez minutos pro macarrão", """{"seconds":600,"label":"macarr\u00E3o"}""")]
    [InlineData("me avisa daqui a uma hora e meia", """{"seconds":5400,"label":""}""")]
    [InlineData("timer de 2 horas e vinte e cinco minutos", """{"seconds":8700,"label":""}""")]
    [InlineData("timer de meia hora", """{"seconds":1800,"label":""}""")]
    [InlineData("o que tem na lista de compras?", """{"action":"show","list":"compras"}""")]
    [InlineData("o que tem na lista de compras do João?", null)]
    [InlineData("me avisa daqui a pouco", null)]
    [InlineData("timer de dez minutos para o arroz e outro de vinte para o feijão", null)]
    [InlineData("coloca um timer para sete horas", null)]
    [InlineData("timer de dez minutos e me conta uma piada", null)]
    [InlineData("cancela o timer de dez minutos", null)]
    public void Timer_sem_modelo(string said, string? args) => Assert.Equal(args, QuickCommands.Match(said, DateTime.Now)?.ArgumentsJson);

    [Theory]
    [InlineData("me lembra de ligar pro dentista amanhã", false)]
    [InlineData("me lembra amanhã às oito", true)]
    [InlineData("às 14:30", true)]
    [InlineData("amanhã de manhã", true)]
    public void Lembrete_confere_se_a_hora_foi_dita(string said, bool has) => Assert.Equal(has, SextaFeira.Infrastructure.Tools.PersonalTools.MentionsHour(said));

    [Fact]
    public void Nota_calcula_as_datas_citadas_e_traz_a_dica_do_assunto()
    {
        var monday = new DateTime(2026, 12, 21, 22, 8, 0);
        var note = SystemPromptBuilder.BuildContextNote([], userText: "me lembra amanhã e na sexta", localNow: monday);
        Assert.Contains("amanhã = 2026-12-22", note);
        Assert.Contains("sexta = 2026-12-25", note);
        Assert.Contains("segunda = 2026-12-28", SystemPromptBuilder.BuildContextNote([], userText: "na segunda", localNow: monday));
        Assert.Contains("get_weather", SkillLibrary.Hint("vai chover hoje?", []));
        Assert.Null(SkillLibrary.Hint("tem e-mail novo?", [])); // Gmail desconectado
        Assert.Null(SkillLibrary.Hint("oi, tudo bem?", []));
    }

    [Theory]
    [InlineData("a senha do banco é 9090", true)]
    [InlineData("CPF 123.456.789-00", true)]
    [InlineData("cartão 4111 1111 1111 1111", true)]
    [InlineData("é alérgica a camarão e tem 30 anos", false)]
    public void Memoria_recusa_segredos(string fact, bool secret) => Assert.Equal(secret, SextaFeira.Infrastructure.Tools.BuiltinTools.LooksSecret(fact));
}

public class WakeWordTests
{
    private static readonly string[] Words = ["sexta-feira", "sexta feira", "sexta", "friday"];

    [Theory]
    [InlineData("Sexta-feira, que horas são?", "que horas são?")]
    [InlineData("Ei Sexta, toca uma música", "toca uma música")]
    [InlineData("ok sexta feira qual a previsão", "qual a previsão")]
    [InlineData("Hey Friday, what's up", "what's up")]
    [InlineData("Sesta-Feira, qual é a capital do Japão?", "qual é a capital do Japão?")]
    [InlineData("Cesta feira, toca música", "toca música")]
    [InlineData("Que horas são, Sexta-Feira?", "Que horas são")]
    [InlineData("Que horas são? Sexta-feira.", "Que horas são?")] // pontuação real do Parakeet
    [InlineData("Que horas são sexta-feira?", "Que horas são?")]
    [InlineData("Olá, sexta-feira você está me ouvindo?", "você está me ouvindo?")]
    [InlineData("Sex-feira, como está o tempo?", "como está o tempo?")]
    public void Detecta_e_remove_palavra_de_ativacao(string input, string expected)
    {
        Assert.True(WakeWord.TryStrip(input, Words, out var command));
        Assert.Equal(expected, command);
    }

    [Theory]
    [InlineData("hoje é sexta, finalmente")]
    [InlineData("vamos sair na sexta-feira à noite")]
    [InlineData("que horas são?")]
    [InlineData("festa hoje à noite?")]
    [InlineData("a loja abre quinta, sexta-feira")]
    [InlineData("eu viajo na sexta-feira")]
    [InlineData("testa esse código pra mim")]
    public void Nao_ativa_quando_sexta_e_so_um_dia_da_semana(string input)
    {
        Assert.False(WakeWord.TryStrip(input, Words, out _));
    }

    [Fact]
    public void So_o_nome_retorna_comando_vazio()
    {
        Assert.True(WakeWord.TryStrip("Sexta-feira!", Words, out var command));
        Assert.Equal("", command);
    }
}

public class OllamaTextToolCallTests
{
    private static readonly IReadOnlyList<ToolSpec> Tools =
        [new ToolSpec("get_weather", "clima", JsonDocument.Parse("""{"type":"object","properties":{"city":{"type":"string"}}}""").RootElement)];

    [Fact]
    public void Recupera_chamada_escrita_como_texto()
    {
        Assert.True(OllamaEngine.TryParseTextToolCall("""{"name": "get_weather", "parameters": {"city": "Recife"}}""", Tools, out var call));
        Assert.Equal("get_weather", call.Name);
        Assert.Contains("Recife", call.ArgumentsJson);
    }

    [Fact]
    public void Ignora_ferramenta_inexistente()
    {
        Assert.False(OllamaEngine.TryParseTextToolCall("""{"name": "get_time", "parameters": {}}""", Tools, out _));
    }
}

public class ConversationAgentTests
{
    /// <summary>Engine falsa que segue um roteiro de respostas.</summary>
    private sealed class ScriptedEngine(params Func<ChatRequest, IEnumerable<ChatEvent>>[] script) : IChatEngine
    {
        private int _call;
        public List<ChatRequest> Requests { get; } = [];
        public string Id => "fake";
        public string DisplayName => "Fake";
        public bool IsLocal => true;
        public string CurrentModel => "fake-1";
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "ok"));

        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(request);
            foreach (var e in script[Math.Min(_call++, script.Length - 1)](request))
            {
                await Task.Yield();
                yield return e;
            }
        }
    }

    private sealed class FakeSettings : ISettingsStore
    {
        public AssistantSettings Current { get; } = new() { ActiveEngine = "fake", UserName = "Rafael" };
        public Task SaveAsync(AssistantSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<AssistantSettings>? Changed { add { } remove { } }
    }

    private sealed class NoMemory : IMemoryStore
    {
        public Task<MemoryItem> SaveAsync(string text, CancellationToken ct = default) => Task.FromResult(new MemoryItem("1", text, DateTime.UtcNow));
        public Task<IReadOnlyList<MemoryItem>> SearchAsync(string query, int limit = 4, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryItem>>([]);
        public Task<IReadOnlyList<MemoryItem>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryItem>>([]);
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class EchoTool : ITool
    {
        public int Calls;
        public ToolSpec Spec { get; } = new("echo", "repete", JsonDocument.Parse("""{"type":"object","properties":{"text":{"type":"string"}}}""").RootElement);
        public string Source => "builtin";
        public Task<string> InvokeAsync(JsonElement arguments, ToolContext context, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult("eco: " + arguments.GetProperty("text").GetString());
        }
    }

    private static ConversationAgent CreateAgent(IChatEngine engine, ITool tool)
    {
        var settings = new FakeSettings();
        return new ConversationAgent(new EngineRouter([engine], settings), new ToolRegistry([tool], [], settings),
            new NoMemory(), settings, NullLogger<ConversationAgent>.Instance);
    }

    [Fact]
    public async Task Executa_ferramenta_e_devolve_resultado_ao_modelo()
    {
        var engine = new ScriptedEngine(
            _ => [new TextDelta("Deixa eu ver. "), new ToolCallsRequested([new ToolCall("c1", "echo", """{"text":"oi"}""")])],
            req => [new TextDelta(req.Messages.Last().Content.Contains("eco: oi") ? "O resultado foi oi." : "Não vi o resultado.")]);
        var tool = new EchoTool();
        var conversation = new Conversation("t");

        var events = new List<AgentEvent>();
        await foreach (var e in CreateAgent(engine, tool).RunTurnAsync(conversation, "testa", new ToolContext("t", null)))
            events.Add(e);

        Assert.Equal(1, tool.Calls);
        var done = events.OfType<AgentTurnCompleted>().Single();
        Assert.Equal("Deixa eu ver. O resultado foi oi.", done.Text);
        Assert.Equal(["Deixa eu ver.", "O resultado foi oi."], events.OfType<AgentSentence>().Select(s => s.Text));
        // histórico: user, assistant(tool call), tool, assistant
        Assert.Equal([Roles.User, Roles.Assistant, Roles.Tool, Roles.Assistant], conversation.Snapshot(50).Select(m => m.Role));
    }

    [Fact]
    public async Task Mantem_contexto_entre_turnos_e_nota_de_contexto_fica_com_cada_fala()
    {
        var engine = new ScriptedEngine(_ => [new TextDelta("Certo.")]);
        var agent = CreateAgent(engine, new EchoTool());
        var conversation = new Conversation("t");

        await foreach (var _ in agent.RunTurnAsync(conversation, "procura a primeira", new ToolContext("t", null))) { }
        await foreach (var _ in agent.RunTurnAsync(conversation, "procura a segunda", new ToolContext("t", null))) { }

        var last = engine.Requests.Last();
        Assert.Equal(3, last.Messages.Count); // primeira, Certo., segunda
        Assert.Equal(engine.Requests[0].Messages[0].Content, last.Messages[0].Content); // o que já foi lido não muda (cache do modelo)
        Assert.EndsWith("</nota>", last.Messages[2].Content);
        Assert.StartsWith("procura a segunda\n", last.Messages[2].Content);
        // O prompt de sistema é idêntico entre turnos (cache do modelo).
        Assert.Equal(engine.Requests[0].SystemPrompt, last.SystemPrompt);
    }

    [Fact]
    public async Task Mesma_ferramenta_repetida_para_na_segunda()
    {
        var engine = new ScriptedEngine(_ => [new ToolCallsRequested([new ToolCall("c", "echo", """{"text":"oi"}""")])]);
        var tool = new EchoTool();
        var events = new List<AgentEvent>();
        await foreach (var e in CreateAgent(engine, tool).RunTurnAsync(new Conversation("t"), "procura isso", new ToolContext("t", null)))
            events.Add(e);

        Assert.Equal(1, tool.Calls);
        Assert.StartsWith("Procurei, mas não consegui", events.OfType<AgentTurnCompleted>().Single().Text);
    }

    [Theory]
    [InlineData("Pode testar à vontade.", "Pode testar à vontade.")]
    [InlineData("Testando você!", "Não entendi bem. Me fala de outro jeito?")] // insistiu no eco
    public async Task Papagaio_nunca_vira_voz_nem_historico(string second, string expected)
    {
        var n = 0;
        var engine = new ScriptedEngine(_ => [new TextDelta(n++ == 0 ? "Testando você!" : second)], _ => [new TextDelta(second)]);
        var conversation = new Conversation("t");
        var events = new List<AgentEvent>();
        await foreach (var e in CreateAgent(engine, new EchoTool()).RunTurnAsync(conversation, "Eu estou testando você!", new ToolContext("t", null)))
            events.Add(e);

        Assert.Equal(expected, events.OfType<AgentTurnCompleted>().Single().Text);
        Assert.Equal(expected, string.Join(" ", events.OfType<AgentSentence>().Select(s => s.Text)));
        Assert.DoesNotContain(conversation.Snapshot(50), m => m.Content == "Testando você!");
    }

    [Fact]
    public async Task Leitura_adiantada_e_o_comeco_exato_do_proximo_pedido()
    {
        var engine = new ScriptedEngine(_ => [new TextDelta("Certo.")]);
        var agent = CreateAgent(engine, new EchoTool());
        var conversation = new Conversation("t");
        for (var i = 0; i < 20; i++)
        {
            await foreach (var _ in agent.RunTurnAsync(conversation, $"fala {i}", new ToolContext("t", null))) { }
            var before = conversation.Count;
            await agent.PrefetchAsync(conversation, default);
            Assert.Equal(before, conversation.Count); // não deixa rastro
            var ahead = engine.Requests[^1];
            await foreach (var _ in agent.RunTurnAsync(conversation, $"outra {i}", new ToolContext("t", null))) { }
            var real = engine.Requests[^1];
            Assert.Equal(ahead.SystemPrompt, real.SystemPrompt);
            Assert.Equal(ahead.Messages.SkipLast(1).Select(m => m.Content), real.Messages.SkipLast(1).Select(m => m.Content));
        }
    }

    [Theory]
    [InlineData("Vou checar o clima.")]
    [InlineData("Vou ver o que tem na sua lista de compras agora.")]
    [InlineData("Deixa eu dar uma olhada.")]
    public async Task Anuncio_sem_acao_e_cobrado_uma_vez(string announcement)
    {
        var engine = new ScriptedEngine(_ => [new TextDelta(announcement)], _ => [new ToolCallsRequested([new ToolCall("1", "echo", """{"text":"x"}""")])], _ => [new TextDelta("Vai chover.")]);
        var conversation = new Conversation("t");
        var events = new List<AgentEvent>();
        await foreach (var e in CreateAgent(engine, new EchoTool()).RunTurnAsync(conversation, "vai chover?", new ToolContext("t", null))) events.Add(e);
        Assert.Single(events.OfType<AgentToolStarted>());
        Assert.EndsWith("Vai chover.", events.OfType<AgentTurnCompleted>().Single().Text);
        Assert.Contains("chame a ferramenta", engine.Requests[1].Messages[^1].Content);
        Assert.DoesNotContain(conversation.All(), m => m.Content.Contains("<nota>"));
    }

    [Theory]
    [InlineData("Vou te contar o clima? Aqui está tudo bem.")]
    [InlineData("Quer que eu veja? Posso olhar depois.")]
    [InlineData("Vou pesquisar isso?")]
    public async Task Resposta_normal_nao_e_cobrada(string answer)
    {
        var engine = new ScriptedEngine(_ => [new TextDelta(answer)]);
        await foreach (var _ in CreateAgent(engine, new EchoTool()).RunTurnAsync(new Conversation("t"), "oi", new ToolContext("t", null))) { }
        Assert.Single(engine.Requests);
    }

    [Fact]
    public async Task Rodada_vazia_tenta_de_novo_sem_ferramentas()
    {
        var engine = new ScriptedEngine(_ => [], req => [new TextDelta(req.Tools.Count == 0 ? "Respondi." : "")]);
        var events = new List<AgentEvent>();
        await foreach (var e in CreateAgent(engine, new EchoTool()).RunTurnAsync(new Conversation("t"), "oi", new ToolContext("t", null)))
            events.Add(e);
        Assert.Equal("Respondi.", events.OfType<AgentTurnCompleted>().Single().Text);
    }
}
