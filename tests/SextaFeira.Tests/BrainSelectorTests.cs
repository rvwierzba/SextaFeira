using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using Xunit;

namespace SextaFeira.Tests;

public class BrainSelectorTests
{
    private static readonly string[] Models = ["gemini-3.8-flash", "gemini-3.1-flash-lite", "gemini-3.1-pro-preview", "gemini-3.6-flash"];

    [Theory]
    [InlineData("Gemini 3.1 Flash Lite", "gemini-3.1-flash-lite")]
    [InlineData("3,6", "gemini-3.6-flash")]
    [InlineData("gemini-3.8-flash", "gemini-3.8-flash")]
    [InlineData("3.1 pro", "gemini-3.1-pro-preview")]
    public void Entende_o_modelo_do_jeito_que_se_fala(string said, string expected) =>
        Assert.Equal([expected], BrainSelector.Match(said, Models));

    [Fact]
    public void Pedido_ambiguo_ou_inexistente_nao_escolhe_por_conta()
    {
        Assert.Equal(2, BrainSelector.Match("3.1", Models).Count);
        Assert.Empty(BrainSelector.Match("9.9 turbo", Models));
        Assert.Empty(BrainSelector.Match("gemini", Models));
    }

    [Fact]
    public async Task So_troca_depois_que_o_modelo_novo_responde()
    {
        var (selector, store, _) = Create(m => m.Contains("pro") ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
        var (ok, message) = await selector.SwitchAsync(null, "3.1 pro");
        Assert.False(ok);
        Assert.Contains("continuo como estava", message);
        Assert.Equal("gemini-3.8-flash", store.Current.Gemini.Model);

        Assert.True((await selector.SwitchAsync(null, "3.1 flash lite")).Ok);
        Assert.Equal("gemini-3.1-flash-lite", store.Current.Gemini.Model);
        Assert.Equal("auto", store.Current.ActiveEngine); // trocar o modelo não desliga o automático
        Assert.Equal("teste", store.Current.Gemini.ApiKey);
    }

    [Fact]
    public async Task Chave_sem_creditos_e_explicada()
    {
        var (selector, _, _) = Create(_ => HttpStatusCode.PaymentRequired);
        Assert.Contains("sem créditos", (await selector.SwitchAsync(null, "3.6")).Message);
    }

    [Fact]
    public async Task Lembra_os_modelos_recusados_ate_voltarem_a_responder()
    {
        var status = HttpStatusCode.NotFound;
        var (selector, store, _) = Create(m => m.Contains("pro") ? status : HttpStatusCode.ServiceUnavailable);
        await selector.SwitchAsync(null, "3.1 pro");
        await selector.SwitchAsync(null, "3.6"); // sobrecarga passa sozinha: não marca
        Assert.Equal(["gemini-3.1-pro-preview"], (await selector.DescribeAsync()).Unavailable.Keys);

        store.Current.Gemini.ApiKey = "outra"; // chave nova pode ter acesso
        Assert.Empty((await selector.DescribeAsync()).Unavailable);
        store.Current.Gemini.ApiKey = "teste";

        status = HttpStatusCode.OK;
        Assert.True((await selector.SwitchAsync(null, "3.1 pro")).Ok);
        Assert.Empty((await selector.DescribeAsync()).Unavailable);
    }

    [Theory]
    [InlineData("Quota exceeded for metric: free_tier_requests, limit: 0, model: gemini-3.1-pro", "None")]
    [InlineData("limit: 20 ... quotaId: GenerateRequestsPerDayPerProjectPerModel-FreeTier", "Day")]
    [InlineData("limit: 5 ... quotaId: GenerateRequestsPerMinutePerProjectPerModel-FreeTier", "Minute")]
    public void Explica_qual_cota_acabou(string error, string expected) =>
        Assert.Equal(expected, OpenAiCompatibleEngine.QuotaOf(error).ToString());

    [Fact]
    public async Task Lista_so_modelos_de_conversa()
    {
        var (selector, _, _) = Create(_ => HttpStatusCode.OK);
        var info = await selector.DescribeAsync();
        Assert.Equal(Models.Order(), info.Models.Order());
    }

    [Fact]
    public async Task Por_voz_nao_da_para_cair_em_servico_pago()
    {
        var (selector, store, http) = Create(_ => HttpStatusCode.OK);
        store.Current.OpenAI.ApiKey = "teste";
        using var args = JsonDocument.Parse("""{"engine":"openai"}""");
        Assert.StartsWith("Erro", await selector.CreateTool().InvokeAsync(args.RootElement, new ToolContext("c", null), default));
        Assert.Equal("auto", store.Current.ActiveEngine);
        Assert.Equal(0, http.Calls);
    }

    private static (BrainSelector, Store, Handler) Create(Func<string, HttpStatusCode> status)
    {
        var store = new Store();
        var http = new Handler(status);
        return (new BrainSelector(new EngineRouter([new GeminiEngine(http, store), new OpenAiEngine(http, store), new OllamaEngine(http, store, NullLogger<OllamaEngine>.Instance)], store), store), store, http);
    }

    private sealed class Handler(Func<string, HttpStatusCode> status) : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            if (r.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data = Models
                    .Concat(["gemini-3.1-flash-image", "gemini-embedding-001", "gemini-3.8-flash-live", "veo-3"]).Select(id => new { id = "models/" + id }) })) };
            using var doc = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
            return new(status(doc.RootElement.GetProperty("model").GetString()!)) { Content = new StringContent("data: [DONE]\n") };
        }
    }

    private sealed class Store : ISettingsStore
    {
        public AssistantSettings Current { get; private set; } = new() { Gemini = { ApiKey = "teste", Model = "gemini-3.8-flash" } };
        public Task SaveAsync(AssistantSettings s, CancellationToken ct = default) { Current = s; Changed?.Invoke(s); return Task.CompletedTask; }
        public event Action<AssistantSettings>? Changed;
    }
}
