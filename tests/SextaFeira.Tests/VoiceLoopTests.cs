using System.Net;
using System.Text;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>Falhas vistas no uso real: ela respondendo ao próprio eco e o Gemini sobrecarregado (503).</summary>
public class VoiceLoopTests
{
    private static readonly string[] Wake = ["sexta-feira", "sexta"];

    [Theory] // transcrições reais do eco dela mesma, tortas demais para reconhecer pelo texto
    [InlineData("Abra as configuracos e colo machave gratuita de Grokou Udu Gemini, ou U in Stale Oalama.")]
    [InlineData("Este é o seu seribro, não momento. Não tem modelo de língua e responde.")]
    public void Fala_ouvida_por_cima_da_voz_dela_e_ignorada_mesmo_na_janela(string heard)
    {
        const string spoken = "Estou sem cérebro no momento: nenhum modelo de linguagem respondeu. Abra as configurações e cole uma chave gratuita da Groq ou do Gemini, ou instale o Ollama.";
        var d = ConversationGate.Decide(heard, new GateContext(Wake, true, true, false, false, spoken, HeardOverSpeaker: true, InConversation: true));
        Assert.Equal(GateAction.Ignore, d.Action);
    }

    [Fact]
    public void Por_cima_da_voz_dela_o_nome_ainda_funciona()
    {
        var c = new GateContext(Wake, true, true, true, false, "O tempo em Curitiba está bom.", HeardOverSpeaker: true);
        Assert.Equal(GateAction.Respond, ConversationGate.Decide("Sexta-Feira, e amanhã?", c).Action);
        Assert.Equal(GateAction.Stop, ConversationGate.Decide("para", c).Action);
    }

    [Fact] // visto no uso real: a pergunta era ignorada porque ela ainda estava falando
    public void Quem_esta_conversando_pode_perguntar_por_cima_sem_repetir_o_nome()
    {
        var c = new GateContext(Wake, true, true, true, false, "Posso pesquisar na web, checar o clima ou abrir sites no seu computador.", true, InConversation: true);
        Assert.Equal(GateAction.Respond, ConversationGate.Decide("Você consegue ver minha localização?", c).Action);
        Assert.Equal(GateAction.Ignore, ConversationGate.Decide("Pesquisar na web, checar o clima ou abrir sites no seu computador.", c).Action);
        Assert.Equal(GateAction.Ignore, ConversationGate.Decide("aham", c).Action);
        Assert.Equal(GateAction.Ignore, ConversationGate.Decide("Você consegue ver minha localização?", c with { InConversation = false }).Action);
    }

    [Theory]
    [InlineData("Me lembra de.", true)]
    [InlineData("Coloca leite, pão e", true)]
    [InlineData("Qual é a capital da?", true)]
    [InlineData("Me lembra...", true)]
    [InlineData("Que horas são?", false)]
    [InlineData("Me lembra de beber água às oito.", false)]
    [InlineData("Mas por quê?", false)]
    [InlineData("É.", false)]
    [InlineData("E em São Paulo?", false)]
    public void Percebe_frase_que_ficou_no_ar(string text, bool unfinished) => Assert.Equal(unfinished, EndOfTurn.LooksUnfinished(text));

    [Fact]
    public void Comeco_da_resposta_gravado_junto_e_cortado()
    {
        Assert.Equal("Você está me ouvindo?", ConversationGate.TrimEcho("Você está me ouvindo? Pode falar.", "Pode falar."));
        Assert.Equal("Que horas são?", ConversationGate.TrimEcho("Que horas são?", "Pode falar."));
    }

    [Fact]
    public async Task Gemini_lento_perde_a_corrida_para_o_reserva()
    {
        var http = new ModelHandler(_ => HttpStatusCode.OK, m => m == "gemini-3.8-flash" ? 15000 : 0);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("oi", await Ask(new GeminiEngine(http, new Settings())));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), sw.Elapsed.ToString());
        Assert.Equal(["gemini-3.8-flash", "gemini-3.1-flash-lite"], http.Models);
    }

    [Theory]
    [InlineData("Você vem na sexta-feira?")]
    [InlineData("Amanhã é sexta-feira?")]
    public void Dia_da_semana_em_pergunta_nao_ativa(string text) => Assert.False(WakeWord.TryStrip(text, Wake, out _));

    [Fact]
    public async Task Gemini_sobrecarregado_passa_para_outro_modelo_e_lembra_disso()
    {
        var http = new ModelHandler(m => m == "gemini-3.8-flash" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        var engine = new GeminiEngine(http, new Settings());
        Assert.Equal("oi", await Ask(engine));
        Assert.Equal(["gemini-3.8-flash", "gemini-3.1-flash-lite"], http.Models);
        await Ask(engine);
        Assert.Equal("gemini-3.1-flash-lite", http.Models[2]);
    }

    [Fact]
    public async Task Chave_recusada_nao_fica_trocando_de_modelo()
    {
        var http = new ModelHandler(_ => HttpStatusCode.Forbidden);
        await Assert.ThrowsAsync<HttpRequestException>(() => Ask(new GeminiEngine(http, new Settings())));
        Assert.Single(http.Models);
    }

    private static async Task<string> Ask(IChatEngine engine)
    {
        var text = new StringBuilder();
        await foreach (var e in engine.StreamChatAsync(new ChatRequest("s", [AgentMessage.User("oi")], [])))
            if (e is TextDelta d) text.Append(d.Text);
        return text.ToString();
    }

    private sealed class ModelHandler(Func<string, HttpStatusCode> status, Func<string, int>? delayMs = null) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Models { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var model = doc.RootElement.GetProperty("model").GetString()!;
            Models.Add(model);
            if (delayMs != null) await Task.Delay(delayMs(model), ct);
            return new HttpResponseMessage(status(model)) { Content = new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"oi\"}}]}\n\ndata: [DONE]\n") };
        }
    }

    private sealed class Settings : ISettingsStore
    {
        public AssistantSettings Current { get; } = new() { Gemini = { ApiKey = "teste", Model = "gemini-3.8-flash" } };
        public Task SaveAsync(AssistantSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<AssistantSettings>? Changed { add { } remove { } }
    }
}
