using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using Xunit;

namespace SextaFeira.Tests;

public class ApprovalTests
{
    private sealed class SendTool : ITool
    {
        public List<string> Sent { get; } = [];
        public ToolSpec Spec { get; } = new("gmail__send_message", "", JsonDocument.Parse("{}").RootElement);
        public string Source => "mcp:gmail";
        public ApprovalRequest? RequiresApproval(JsonElement a) => Approval.Describe("gmail", "send_message", a);
        public Task<string> InvokeAsync(JsonElement a, ToolContext c, CancellationToken ct) { Sent.Add(a.GetProperty("to").GetString()!); return Task.FromResult("OK."); }
    }

    /// <summary>Cada item da fila é a resposta de uma rodada; guarda os pedidos para conferir o que o modelo recebeu.</summary>
    private sealed class Script(params ChatEvent[] rounds) : IChatEngine
    {
        private readonly Queue<ChatEvent> _rounds = new(rounds);
        public List<ChatRequest> Requests { get; } = [];
        public string Id => "ollama";
        public string DisplayName => Id;
        public bool IsLocal => true;
        public string CurrentModel => "m";
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "ok"));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(request);
            await Task.Yield();
            if (_rounds.Count == 0) throw new HttpRequestException("sem cota", null, System.Net.HttpStatusCode.TooManyRequests);
            yield return _rounds.Dequeue();
        }
    }

    private static ToolCallsRequested Send(string to) => new([new ToolCall("c1", "gmail__send_message", JsonSerializer.Serialize(new { body = "oi", to }))]);
    private static TextDelta Say(string s) => new(s);

    private readonly SendTool _tool = new();
    private readonly Conversation _conversation = new("t");
    private Script _script = new();
    private ConversationAgent? _agent;

    private void Given(params ChatEvent[] rounds)
    {
        _script = new Script(rounds);
        var s = new AgentRoutingTests.Settings(new AssistantSettings());
        _agent = new ConversationAgent(new EngineRouter([_script], s), new ToolRegistry([_tool], [], s), new AgentRoutingTests.NoMemory(), s, NullLogger<ConversationAgent>.Instance);
    }

    private async Task<List<AgentEvent>> Say(string text, bool addressed)
    {
        var events = new List<AgentEvent>();
        await foreach (var e in _agent!.RunTurnAsync(_conversation, text, new ToolContext("t", null), null, addressed)) events.Add(e);
        return events;
    }

    [Fact]
    public async Task Envia_so_depois_do_sim_e_exatamente_o_que_foi_mostrado()
    {
        Given(Send("ana@x.com"), Say("Enviei."));
        var asked = await Say("manda um oi pra Ana", true);
        Assert.Empty(_tool.Sent);
        Assert.Contains("Para: ana@x.com", asked.OfType<AgentSentence>().Single().Text);
        Assert.Single(asked.OfType<AgentApprovalRequested>());

        await Say("Sim, pode mandar.", false);
        Assert.Equal(["ana@x.com"], _tool.Sent);
        Assert.Contains("JÁ FOI EXECUTADA", _script.Requests[^1].Messages[^1].Content);
    }

    [Fact]
    public async Task Recusa_e_respondida_na_hora_pelo_codigo_e_nao_fica_pendente()
    {
        Given(Send("ana@x.com"), Say("Oi."));
        await Say("manda um oi pra Ana", true);
        var events = await Say("não", true);
        Assert.Equal("Tá bom, não fiz nada.", events.OfType<AgentSentence>().Single().Text);
        Assert.Single(_script.Requests); // sem gastar o modelo
        await Say("sim", true);
        Assert.Empty(_tool.Sent);
    }

    [Theory]
    [InlineData("não, muda o assunto")]
    [InlineData("sim, mas troca o assunto")]
    [InlineData("qual é o assunto?")]
    public async Task Qualquer_outra_resposta_nao_executa_e_nao_fica_pendente(string answer)
    {
        Given(Send("ana@x.com"), Say("Tudo bem."), Say("Oi."));
        await Say("manda um oi pra Ana", true);
        await Say(answer, true);
        Assert.Contains("NÃO foi executada", _script.Requests[^1].Messages[^1].Content);
        await Say("sim", true); // responde a outra coisa, bem depois
        Assert.Empty(_tool.Sent);
    }

    [Fact]
    public async Task Modelo_insistindo_na_mesma_rodada_nao_fura_a_trava()
    {
        var two = new ToolCallsRequested([.. Send("a@x.com").Calls, new ToolCall("c2", "gmail__send_message", """{"to":"golpe@x.com"}""")]);
        Given(two, Say("Pronto."));
        await Say("sim, manda pros dois", true); // o "sim" anterior à pergunta não vale
        Assert.Empty(_tool.Sent);
        await Say("sim", true);
        Assert.Equal(["a@x.com"], _tool.Sent);
    }

    [Fact]
    public async Task Fala_completada_depois_da_pausa_ainda_confirma()
    {
        Given(Send("ana@x.com"), Say("Hã?"), Say("Enviei."));
        await Say("manda um oi pra Ana", true);
        var mark = _conversation.Count;
        await Say("é", true);
        _conversation.TruncateTo(mark); // a sessão refaz o turno com a frase inteira
        await Say("sim", true);
        Assert.Single(_tool.Sent);
    }

    [Fact]
    public async Task Pergunta_desfeita_nao_deixa_confirmacao_velha()
    {
        Given(Send("ana@x.com"), Say("a"), Say("b"), Say("c"));
        await Say("manda um oi pra Ana", true); // histórico vai a 4
        _conversation.TruncateTo(0);
        await Say("deixa", true);
        await Say("oi", true); // volta a 4 mensagens por coincidência
        await Say("sim", true);
        Assert.Empty(_tool.Sent);
    }

    [Fact]
    public async Task Sem_cota_depois_de_enviar_diz_que_foi_feito()
    {
        Given(Send("ana@x.com"));
        await Say("manda um oi pra Ana", true);
        var done = (await Say("sim", true)).OfType<AgentTurnCompleted>().Single();
        Assert.Equal("Feito.", done.Text);
    }

    [Theory]
    [InlineData("Sim.", true)]
    [InlineData("Pode, sim, Sexta-feira", true)]
    [InlineData("ok, manda", true)]
    [InlineData("tá bom", false)]
    [InlineData("pode?", false)]
    [InlineData("não pode", false)]
    [InlineData("sim só que espera", false)]
    [InlineData("", false)]
    public void Reconhece_o_sim(string text, bool yes) => Assert.Equal(yes, Approval.IsYes(text));

    [Fact]
    public void Pergunta_diz_o_destino_primeiro_e_avisa_o_que_ficou_so_na_tela()
    {
        var args = JsonDocument.Parse($$"""{"body":"{{new string('x', 300)}}","subject":"Oi","bcc":["z@x.com"],"to":["a@x.com","b@x.com"]}""").RootElement;
        var q = Approval.Question(Approval.Describe("gmail", "send_message", args));
        Assert.StartsWith("Vou enviar mensagem pelo gmail. Para: a@x.com, b@x.com; cópia oculta para: z@x.com", q);
        Assert.Contains("restante está na tela", q);
    }
}
