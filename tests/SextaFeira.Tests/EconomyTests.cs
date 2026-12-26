using System.Net;
using System.Text;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Mcp;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>O Gemma grátis lê 16 mil tokens por minuto em cada modelo: o que se gasta à toa vira silêncio depois.</summary>
public class EconomyTests
{
    [Fact]
    public void Esquema_do_servico_perde_o_que_o_modelo_nao_usa_e_guarda_os_campos()
    {
        var schema = JsonDocument.Parse("""
            {"type":"object","description":"Request message","$defs":{"Guest":{"type":"object"}},"required":["title"],
             "properties":{"title":{"type":"string","description":"COMPRIDO"},
                           "kind":{"type":"string","enum":["A"],"x-google-enum-descriptions":["muito texto"],"deprecated":true}}}
            """.Replace("COMPRIDO", string.Concat(Enumerable.Repeat("texto comprido ", 40)))).RootElement;
        var slim = McpTool.Slim(schema);
        Assert.InRange(slim.GetProperty("properties").GetProperty("title").GetProperty("description").GetString()!.Length, 100, 201);
        Assert.Equal("A", slim.GetProperty("properties").GetProperty("kind").GetProperty("enum")[0].GetString());
        Assert.DoesNotContain("x-google", slim.GetRawText());
        Assert.False(slim.TryGetProperty("$defs", out _)); // ninguém mais aponta para lá
        Assert.Equal("title", slim.GetProperty("required")[0].GetString());
    }

    private sealed class T(string name, string source) : ITool
    {
        public ToolSpec Spec { get; } = new(name, "", default);
        public string Source => source;
        public Task<string> InvokeAsync(JsonElement arguments, ToolContext context, CancellationToken ct) => Task.FromResult("");
    }

    [Theory]
    [InlineData("que dia é a minha consulta?", "", false, "agenda__list_events", true)]
    [InlineData("quanto é doze vezes doze?", "", false, "agenda__list_events", false)]
    [InlineData("quanto é doze vezes doze?", "", false, "calculate", true)]
    [InlineData("lê os meus gimeios", "email", false, "gmail__search_threads", true)] // o ouvido errou a palavra; o sentido apontou o assunto
    [InlineData("nossa, que preguiça", "", true, "calculate", false)]
    [InlineData("nossa, que preguiça", "", true, "web_search", true)]
    public void A_nuvem_so_recebe_as_ferramentas_que_a_fala_pode_usar(string said, string topic, bool chat, string tool, bool offered)
    {
        ITool[] all = [new T("calculate", "builtin"), new T("web_search", "builtin"), new T("agenda__list_events", "mcp:agenda"), new T("gmail__search_threads", "mcp:gmail")];
        Assert.Equal(offered, ToolSelector.Lean(all, [AgentMessage.User(said)], topic, chat).Any(t => t.Spec.Name == tool));
    }

    [Fact]
    public void Orcamento_do_minuto_esquece_o_que_passou()
    {
        var now = 0L;
        var budget = new MinuteBudget(() => now);
        budget.Spend("a", 9000); now = 30_000; budget.Spend("a", 5000);
        Assert.Equal((14000, 0), (budget.Used("a"), budget.Used("b")));
        now = 61_000;
        Assert.Equal(5000, budget.Used("a"));
    }

    [Theory]
    [InlineData("""{"retryDelay": "21s"}""", 22)]
    [InlineData("""{"retryDelay":"5.4s"}""", 6)]
    [InlineData("{}", null)]
    public void Usa_o_prazo_que_o_google_informa(string error, int? seconds) =>
        Assert.Equal(seconds, OpenAiCompatibleEngine.RetryAfter(error)?.TotalSeconds is { } s ? (int)s : null);

    private sealed class Google : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Models { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Models) Models.Add(JsonDocument.Parse(request.Content!.ReadAsStringAsync(ct).Result).RootElement.GetProperty("model").GetString()!);
            await Task.Yield();
            return new(HttpStatusCode.OK) { Content = new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"oi\"}}]}\n\ndata: [DONE]\n\n", Encoding.UTF8, "text/event-stream") };
        }
    }

    [Fact]
    public async Task Os_dois_gemma_se_revezam_antes_de_bater_no_limite()
    {
        var http = new Google();
        var engine = new GeminiEngine(http, new Keyed());
        var big = new ChatRequest(new string('a', 36_000), [AgentMessage.User("oi")], []); // uns 10 mil tokens: cabem uma vez por minuto em cada
        for (var i = 0; i < 2; i++) await foreach (var _ in engine.StreamChatAsync(big)) { }
        Assert.Equal(2, http.Models.Distinct().Count());
    }

    private sealed class Keyed : ISettingsStore
    {
        public AssistantSettings Current { get; } = new() { Gemini = { ApiKey = "chave-de-teste" } };
        public Task SaveAsync(AssistantSettings s, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<AssistantSettings>? Changed { add { } remove { } }
    }

    [Theory]
    [InlineData("Cara, eu fiz uma pergunta simples pra você.", true)]
    [InlineData("a gente vai jantar fora hoje", false)]
    public void Na_conversa_em_andamento_o_que_e_dito_para_ela_nao_fica_para_o_modelo_julgar(string said, bool addressed)
    {
        var d = ConversationGate.Decide(said, new(["sexta-feira"], RequireWakeWord: true, InFollowUpWindow: true, TurnActive: false, CanContinueTurn: false, SpokenNow: ""));
        Assert.Equal((GateAction.Respond, addressed), (d.Action, d.Addressed));
    }
}
