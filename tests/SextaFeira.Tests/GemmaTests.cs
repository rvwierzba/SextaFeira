using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>O Gemma pela internet, com o modelo do aparelho de reserva: vale para a web e para o aplicativo.</summary>
public class GemmaTests
{
    private const string Key = "chave-de-mentira-para-teste";

    [Theory]
    [InlineData("<thought>devo dizer oi</thought>Oi!", "Oi!")]
    [InlineData("\n<thought>\n</thought>\nOi!", "Oi!")]
    [InlineData("<|channel>thought\nhum<channel|>Oi!", "Oi!")]
    [InlineData("<thought>nunca terminou", "")]
    [InlineData("Oi, <thought> no meio fica.", "Oi, <thought> no meio fica.")]
    [InlineData("<", "<")]
    [InlineData("Tudo bem?", "Tudo bem?")]
    public void Pensamento_nao_e_lido_em_voz_alta(string sent, string said)
    {
        foreach (var size in new[] { 1, 3, 100 }) // a marca chega partida em vários pedaços
        {
            var filter = new ThoughtFilter();
            var text = string.Concat(sent.Chunk(size).Select(c => filter.Push(new string(c)))) + filter.Flush();
            Assert.Equal(said, text);
        }
    }

    [Fact]
    public async Task Pede_ao_mais_leve_sem_raciocinio_e_a_reserva_e_so_o_outro_gemma()
    {
        var http = new Google(m => m == "gemma-4-26b-a4b-it" ? (HttpStatusCode.ServiceUnavailable, "") : (HttpStatusCode.OK, ""));
        var engine = new GeminiEngine(http, Store(Key));
        await foreach (var _ in engine.StreamChatAsync(new ChatRequest("s", [AgentMessage.User("oi")], []))) { }
        Assert.Equal(["gemma-4-26b-a4b-it", "gemma-4-31b-it"], http.Asked.Select(b => b.GetProperty("model").GetString()));
        Assert.All(http.Asked, b => Assert.Equal("minimal", b.GetProperty("reasoning_effort").GetString()));
    }

    [Fact]
    public async Task Chave_so_e_guardada_se_o_gemma_responder()
    {
        var store = Store("");
        store.Current.ActiveEngine = "ollama";
        var works = await Selector(new Google(_ => (HttpStatusCode.OK, "")), store).ConnectGemmaAsync($"  {Key}\n");
        Assert.True(works.Ok, works.Message);
        Assert.Equal((Key, "gemma-4-26b-a4b-it", "auto", true), (store.Current.Gemini.ApiKey, store.Current.Gemini.Model, store.Current.ActiveEngine, store.Current.FallbackToLocal));

        foreach (var (code, body, why) in new[]
        {
            (HttpStatusCode.BadRequest, "API key not valid. Please pass a valid API key.", "não é válida"),
            (HttpStatusCode.BadRequest, "Invalid Auth key.", "espere um minuto"),
            (HttpStatusCode.TooManyRequests, "Your prepayment credits are depleted.", "sem faturamento"),
            (HttpStatusCode.PaymentRequired, "", "sem faturamento"),
        })
        {
            store = Store("");
            var (ok, message) = await Selector(new Google(_ => (code, body)), store).ConnectGemmaAsync(Key);
            Assert.False(ok);
            Assert.Contains(why, message);
            Assert.DoesNotContain(Key, message);
            Assert.Equal("", store.Current.Gemini.ApiKey);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("curta")]
    [InlineData("uma frase qualquer colada por engano aqui")]
    public async Task Texto_que_nao_e_chave_nem_sai_daqui(string? text)
    {
        var http = new Google(_ => (HttpStatusCode.OK, ""));
        Assert.False((await Selector(http, Store("")).ConnectGemmaAsync(text)).Ok);
        Assert.Empty(http.Asked);
    }

    [Fact]
    public async Task O_que_veio_de_um_servico_conectado_nao_vai_para_o_plano_gratis()
    {
        var (cloud, local) = (new Fake("gemini", false), new Fake("ollama", true));
        var talk = new Conversation("t");
        await Say(talk, "oi", cloud, local);
        Assert.Equal((1, 0), (cloud.Asked.Count, local.Asked.Count));

        var call = new ToolCall("1", "gmail__search_threads", "{}");
        talk.Add(AgentMessage.User("tem e-mail?")); talk.Add(AgentMessage.Assistant("", [call]));
        talk.Add(AgentMessage.ToolResult(call, "segredo do e-mail")); talk.Add(AgentMessage.Assistant("Tem um da Marina."));
        await Say(talk, "e o que ela quer?", cloud, local);
        Assert.Single(cloud.Asked);
        Assert.Contains(local.Asked[0].Messages, m => m.Content.Contains("segredo do e-mail"));
    }

    [Fact]
    public async Task Sem_internet_a_reserva_assume_e_ela_avisa_se_precisar_acordar()
    {
        var cloud = new Fake("gemini", false) { Fails = new HttpRequestException("sem rede") };
        var events = await Say(new Conversation("t"), "me conta uma curiosidade", cloud, new Fake("ollama", true) { Loaded = false });
        Assert.Contains("só um instante", events.OfType<AgentSentence>().First().Text);
        Assert.Equal("ollama", events.OfType<AgentTurnCompleted>().Single().Engine);
    }

    [Fact]
    public void Reserva_que_nao_foi_baixada_fica_fora_da_fila()
    {
        var router = new EngineRouter([new Fake("gemini", false), new Fake("llama", true) { IsConfigured = false }], Store(Key));
        Assert.Equal(["gemini"], router.ResolveChain().Select(e => e.Id));
        Assert.True(router.HasCloud);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "entendeu errado")]
    public async Task Ouvido_do_aparelho_so_entra_se_passar_na_prova(bool good, string? why)
    {
        var next = 0;
        var ear = new Ear(() => good ? SystemEarExam.Phrases[next++].ToUpperInvariant().TrimEnd('?', '.') : "outra coisa");
        Assert.Equal(why, await SystemEarExam.RunAsync(ear, new Voice(), default));
    }

    [Theory]
    [InlineData(0, true)] // só o tempo de o serviço acordar
    [InlineData(1, false)]
    public async Task Na_prova_so_a_segunda_frase_mede_a_rapidez(int slow, bool passes)
    {
        var next = 0;
        var ear = new Ear(() => { if (next == slow) Thread.Sleep(2700); return SystemEarExam.Phrases[next++]; });
        Assert.Equal(passes, await SystemEarExam.RunAsync(ear, new Voice(), default) == null);
    }

    [Fact]
    public void Mudar_a_taxa_do_som_guarda_a_duracao_e_o_tom()
    {
        var tone = Enumerable.Range(0, 24000).Select(i => (float)Math.Sin(2 * Math.PI * 440 * i / 24000) * 0.5f).ToArray();
        var output = Pcm.ToFloat(Pcm.Resample(Pcm.FromFloat(tone), 24000, 16000));
        Assert.Equal(16000, output.Length);
        Assert.InRange(output.Zip(output.Skip(1)).Count(p => p.First < 0 && p.Second >= 0), 438, 441);
    }

    // ── Apoios ────────────────────────────────────────────────

    private static Memory Store(string key) => new() { Current = new() { Gemini = { ApiKey = key, Model = new AssistantSettings().Gemini.Model, BaseUrl = new AssistantSettings().Gemini.BaseUrl } } };
    private static BrainSelector Selector(Google http, Memory store) => new(new EngineRouter([new GeminiEngine(http, store), new Fake("ollama", true)], store), store);

    private static async Task<List<AgentEvent>> Say(Conversation c, string text, params Fake[] engines)
    {
        var s = Store(Key);
        var agent = new ConversationAgent(new EngineRouter(engines, s), new ToolRegistry([], [], s), new AgentRoutingTests.NoMemory(), s, NullLogger<ConversationAgent>.Instance);
        var events = new List<AgentEvent>();
        await foreach (var e in agent.RunTurnAsync(c, text, new ToolContext("t", null), null, true)) events.Add(e);
        return events;
    }

    private sealed class Fake(string id, bool local) : IChatEngine
    {
        public List<ChatRequest> Asked { get; } = [];
        public Exception? Fails { get; init; }
        public bool Loaded { get; init; } = true;
        public bool IsConfigured { get; init; } = true;
        public string Id => id;
        public string DisplayName => id;
        public bool IsLocal => local;
        public bool MayStudyContent => !local;
        public string CurrentModel => id;
        public Task<bool> IsLoadedAsync(CancellationToken ct = default) => Task.FromResult(Loaded);
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "", []));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest r, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Asked.Add(r);
            await Task.Yield();
            if (Fails != null) throw Fails;
            yield return new TextDelta("Está tudo certo por aqui.");
        }
    }

    private sealed class Google(Func<string, (HttpStatusCode, string)> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<JsonElement> Asked { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct)).RootElement;
            Asked.Add(body);
            var (code, text) = answer(body.GetProperty("model").GetString()!);
            return new(code) { Content = new StringContent(code == HttpStatusCode.OK ? "data: {\"choices\":[{\"delta\":{\"content\":\"oi\"}}]}\n\ndata: [DONE]\n" : text, Encoding.UTF8) };
        }
    }

    private sealed class Memory : ISettingsStore
    {
        public AssistantSettings Current { get; set; } = new();
        public Task SaveAsync(AssistantSettings s, CancellationToken ct = default) { Current = s; Changed?.Invoke(s); return Task.CompletedTask; }
        public event Action<AssistantSettings>? Changed;
    }

    internal sealed class Ear(Func<string> hears, string name = "de teste", bool online = false) : ISystemEar
    {
        public string Name => name;
        public bool Online => online;
        public Task<string?> PrepareAsync(CancellationToken ct) => Task.FromResult<string?>(null);
        public ISystemListening Open(Action<string>? partial = null) { Opened++; return new One(this, partial); }
        public int Opened { get; private set; }
        public int Bytes { get; private set; }
        private sealed class One(Ear ear, Action<string>? partial) : ISystemListening
        {
            public void Write(ReadOnlyMemory<byte> pcm) { ear.Bytes += pcm.Length; partial?.Invoke("que horas"); }
            public Task<string> FinishAsync(CancellationToken ct) => Task.FromResult(ear.Heard());
            public void Cancel() { }
        }
        private string Heard() => hears();
    }

    private sealed class Voice : ITextToSpeech
    {
        public string Status => "";
        public ChannelReader<byte[]> Speak(string text, CancellationToken ct = default, string language = "pt")
        {
            var c = Channel.CreateUnbounded<byte[]>();
            c.Writer.TryWrite(Pcm.ToWav(new byte[48000], 24000)); c.Writer.Complete();
            return c.Reader;
        }
    }
}
