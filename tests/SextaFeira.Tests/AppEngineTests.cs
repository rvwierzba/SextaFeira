using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>O que o aplicativo Android usa para baixar e ligar o modelo dele.</summary>
public sealed class AppEngineTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sexta-app-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private sealed class Http(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<HttpRequestMessage> Seen { get; } = [];
        public List<string> Bodies { get; } = [];
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            if (request.Content != null) Bodies.Add(await request.Content.ReadAsStringAsync(ct));
            return answer(request);
        }
    }

    private static readonly byte[] Data = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
    private static ModelFile Model(byte[] data) => new("m", "m.gguf", "https://exemplo.test/m.gguf", data.Length, Convert.ToHexStringLower(SHA256.HashData(data)));
    private static ModelDownloader Downloader(Http http) => new(http) { RetryDelay = TimeSpan.Zero };

    private static HttpResponseMessage Serve(HttpRequestMessage request, int upTo = int.MaxValue, bool ranges = true)
    {
        var from = ranges ? (int)(request.Headers.Range?.Ranges.First().From ?? 0) : 0;
        var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new ByteArrayContent(Data[from..Math.Min(upTo, Data.Length)]) };
        if (from > 0) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, Data.Length - 1, Data.Length);
        return response;
    }

    [Fact]
    public async Task Continua_de_onde_a_internet_caiu()
    {
        var count = 0;
        var http = new Http(r => Serve(r, count++ == 0 ? 2000 : int.MaxValue));
        var path = await Downloader(http).EnsureAsync(Model(Data), _folder);
        Assert.Equal(Data, await File.ReadAllBytesAsync(path));
        Assert.Equal(2000, http.Seen[1].Headers.Range!.Ranges.First().From);
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Servidor_que_nao_continua_recomeca_do_zero()
    {
        var count = 0;
        var http = new Http(r => Serve(r, count++ == 0 ? 2000 : int.MaxValue, ranges: false));
        Assert.Equal(Data, await File.ReadAllBytesAsync(await Downloader(http).EnsureAsync(Model(Data), _folder)));
    }

    [Fact]
    public async Task Arquivo_adulterado_e_apagado_e_nunca_usado()
    {
        var model = Model(Data) with { Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(new Http(r => Serve(r))).EnsureAsync(model, _folder));
        Assert.False(ModelDownloader.IsReady(model, _folder));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Sem_internet_desiste_e_guarda_o_que_baixou()
    {
        var count = 0;
        var http = new Http(r => count++ == 0 ? Serve(r, 2000) : throw new HttpRequestException("sem rede"));
        await Assert.ThrowsAsync<IOException>(() => Downloader(http).EnsureAsync(Model(Data), _folder));
        Assert.Equal(2000, ModelDownloader.Downloaded(Model(Data), _folder));
    }

    [Theory]
    [InlineData("2000 2000 2000 2000 2750 2750 2750 2750", 4, "F0")] // Galaxy A37: os quatro últimos são os rápidos
    [InlineData("3400 2900 2900 2900 1800 1800 1800 1800", 4, "F")]
    [InlineData("4400 3500 3500 3500", 4, "F")]
    [InlineData("3000 2000 2000 2000 2000 2000 2000 2000", 4, "F")] // um rápido sozinho não basta
    public void Usa_so_os_nucleos_rapidos(string frequencies, int threads, string mask) =>
        Assert.Equal(new FastCores(threads, mask), FastCores.Pick(frequencies.Split(' ').Select(long.Parse).ToList()));

    [Fact]
    public void O_motor_so_atende_este_aparelho()
    {
        var args = LlamaServerProcess.Arguments("/m.gguf", 1234, new FastCores(4, "F0"));
        Assert.Equal("127.0.0.1", args[args.ToList().IndexOf("--host") + 1]);
        Assert.DoesNotContain("--api-key", args); // a chave não pode aparecer na lista de processos
    }

    private static readonly ToolSpec Weather = new("get_weather", "Clima", JsonDocument.Parse("""{"type":"object","properties":{"city":{"type":"string"}}}""").RootElement);

    private static async Task<(List<ChatEvent> Events, List<EngineSpeed> Speeds, Http Http)> Ask(params string[] chunks)
    {
        var http = new Http(_ => new HttpResponseMessage { Content = new StringContent(string.Join("\n\n", chunks.Select(c => "data: " + c)) + "\n\ndata: [DONE]\n\n", Encoding.UTF8) });
        var engine = new LlamaServerEngine(http, "lfm3-br:q4", "http://127.0.0.1:1", "segredo");
        var events = new List<ChatEvent>();
        var speeds = new List<EngineSpeed>();
        engine.Measured += speeds.Add;
        await foreach (var e in engine.StreamChatAsync(new ChatRequest("sistema", [AgentMessage.User("oi")], [Weather], Casual: true))) events.Add(e);
        return (events, speeds, http);
    }

    [Fact]
    public async Task Junta_a_chamada_de_ferramenta_que_chega_em_pedacos()
    {
        var (events, speeds, http) = await Ask(
            """{"choices":[{"delta":{"role":"assistant","content":null}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"get_weather","arguments":"{\"city\":"}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"Joinville\"}"}}]}}]}""",
            """{"choices":[{"finish_reason":"tool_calls","delta":{}}],"timings":{"prompt_n":78,"prompt_per_second":81.5,"predicted_n":12,"predicted_per_second":20.5}}""");
        var call = Assert.Single(Assert.Single(events.OfType<ToolCallsRequested>()).Calls);
        Assert.Equal(("get_weather", """{"city":"Joinville"}"""), (call.Name, call.ArgumentsJson));
        Assert.Equal(new EngineSpeed(78, 81.5, 12, 20.5), Assert.Single(speeds));
        Assert.Equal("Bearer segredo", http.Seen[0].Headers.Authorization!.ToString());
        var body = JsonDocument.Parse(http.Bodies[0]).RootElement;
        Assert.Equal(0, body.GetProperty("id_slot").GetInt32());
        Assert.False(body.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal(50, body.GetProperty("top_k").GetInt32());
    }

    [Fact]
    public async Task Json_escrito_como_texto_nunca_e_falado()
    {
        var (events, _, _) = await Ask("""{"choices":[{"delta":{"content":"{\"name\":\"get_weather\","}}]}""", """{"choices":[{"delta":{"content":"\"arguments\":{\"city\":\"Joinville\"}}"}}]}""");
        Assert.Empty(events.OfType<TextDelta>());
        Assert.Single(events.OfType<ToolCallsRequested>());
    }

    [Fact]
    public async Task Erro_no_meio_da_resposta_aparece() =>
        await Assert.ThrowsAsync<HttpRequestException>(() => Ask("""{"error":{"message":"context"}}"""));

    private static string Release(string tag, string? url = null, string digest = "sha256:", bool draft = false) => $$"""
        {"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":false,"body":"novidades","assets":[{"name":"SextaFeira.apk","size":35000000,
         "digest":"{{digest}}{{new string('a', 64)}}","browser_download_url":"{{url ?? $"https://github.com/rvwierzba/SextaFeira/releases/download/{tag}/SextaFeira.apk"}}"}]}
        """;

    private static AppRelease? Newest(string current, params string[] releases) =>
        AppReleases.Newest(JsonDocument.Parse($"[{string.Join(',', releases)}]").RootElement, Version.Parse(current));

    [Fact]
    public void Atualiza_para_a_versao_mais_nova()
    {
        var found = Newest("0.2.0", Release("android-v0.9.0"), Release("android-v0.10.0"), Release("android-v0.2.0"), Release("v3.12.0"));
        Assert.Equal(new Version(0, 10, 0), found!.Version);
        Assert.Equal(new string('a', 64), found.Package.Sha256);
        Assert.Null(Newest("0.10.0", Release("android-v0.10.0"), Release("android-v0.9.0"))); // nunca volta atrás
    }

    [Theory]
    [InlineData("0.4.1", 52000000, 64, true)]
    [InlineData("nova", 52000000, 64, false)]
    [InlineData("0.4.1", 0, 64, false)]
    [InlineData("0.4.1", 900000000, 64, false)]
    [InlineData("0.4.1", 52000000, 10, false)]
    public void Ficha_da_versao_e_conferida_e_nao_escolhe_o_endereco(string version, long size, int sha, bool ok)
    {
        var card = JsonSerializer.SerializeToElement(new { version, size, sha256 = new string('a', sha), notes = "n", url = "https://exemplo.test/x.apk" });
        var found = AppReleases.FromCard(card);
        Assert.Equal(ok, found != null);
        if (ok) Assert.Equal("https://github.com/rvwierzba/SextaFeira/releases/download/android-v0.4.1/SextaFeira.apk", found!.Package.Url);
    }

    [Fact]
    public void Falha_ao_procurar_atualizacao_diz_o_motivo()
    {
        Assert.Contains("limitou", AppReleases.Why(new HttpRequestException("", null, System.Net.HttpStatusCode.Forbidden)));
        Assert.Contains("internet", AppReleases.Why(new HttpRequestException()));
        Assert.Contains("demorou", AppReleases.Why(new TaskCanceledException()));
    }

    [Fact]
    public void Recusa_versao_de_outro_endereco_sem_conferencia_ou_rascunho()
    {
        Assert.Null(Newest("0.2.0", Release("android-v0.3.0", "https://exemplo.test/SextaFeira.apk")));
        Assert.Null(Newest("0.2.0", Release("android-v0.3.0", digest: "md5:")));
        Assert.Null(Newest("0.2.0", Release("android-v0.3.0", draft: true)));
    }
}
