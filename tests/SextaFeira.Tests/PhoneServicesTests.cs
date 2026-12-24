using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>Os serviços do computador no celular: o que o QR code leva, como fica guardado e por onde o login volta.</summary>
[Collection("dados")]
public sealed class PhoneServicesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sexta-passe-").FullName;
    private readonly string _before = DataPaths.Root;
    public PhoneServicesTests() => DataPaths.Initialize(_dir);
    public void Dispose() { DataPaths.Initialize(_before); Directory.Delete(_dir, true); }

    private sealed class Memory : ISettingsStore
    {
        public AssistantSettings Current { get; set; } = new();
        public Task SaveAsync(AssistantSettings s, CancellationToken ct = default) { Current = s; Changed?.Invoke(s); return Task.CompletedTask; }
        public event Action<AssistantSettings>? Changed;
    }

    private static ServiceRecipe Get(string id) => ServiceCatalog.All.First(s => s.Id == id);

    [Fact]
    public void Acesso_antigo_em_texto_comum_passa_a_cifrado_na_primeira_leitura()
    {
        var (files, path) = (new SecretFiles(), Path.Combine(_dir, "mcp-tokens", "x.json"));
        Assert.Null(files.Read(path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "acesso-antigo");
        Assert.Equal("acesso-antigo", files.Read(path));
        Assert.DoesNotContain("acesso-antigo", File.ReadAllText(path));
        Assert.Equal("acesso-antigo", files.Read(path));
    }

    [Fact]
    public async Task O_codigo_leva_a_chave_e_os_servicos_e_cabe_na_tela()
    {
        var files = new SecretFiles();
        var computer = new ConnectionStore(Path.Combine(_dir, "a.json"), files: files);
        Assert.Null(await PhonePass.CreateAsync(new Memory(), computer, files, default)); // nada para levar

        Assert.Null(computer.Save(Get("gmail"), new Dictionary<string, string?> { ["clientId"] = "id.apps.googleusercontent.com", ["clientSecret"] = "segredo-google" }));
        Assert.Null(computer.Save(Get("spotify"), new Dictionary<string, string?> { ["clientId"] = "id-spotify" }));
        Assert.Null(computer.Save(Get("github"), new Dictionary<string, string?> { ["token"] = "token-github" }));
        await new FileTokenCache(McpManager.GoogleTokens, files).StoreTokensAsync(new() { AccessToken = "curto", RefreshToken = "renova-google", TokenType = "Bearer", ExpiresIn = 3600, ObtainedAt = DateTimeOffset.UtcNow }, default);
        var text = await PhonePass.CreateAsync(new Memory { Current = new() { Gemini = { ApiKey = "chave-de-mentira" } } }, computer, files, default);
        Assert.InRange(text!.Length, 1, PhonePass.MaxBytes);

        File.Delete(McpManager.GoogleTokens);
        var phone = new ConnectionStore(Path.Combine(_dir, "b.json"), files: files);
        var pass = PhonePass.Read(text)!;
        Assert.Equal("chave-de-mentira", pass.Key);
        var (on, missing) = await pass.SaveAsync(phone, files, default);
        Assert.Equal(["GitHub", "Google"], on.Order());
        Assert.Equal(["Spotify"], missing); // o acesso dele muda a cada uso: cada aparelho entra uma vez
        Assert.Equal("token-github", phone.Secrets(Get("github"))["token"]);
        Assert.Equal("id-spotify", phone.Secrets(Get("spotify"))["clientId"]);
        var google = await new FileTokenCache(McpManager.GoogleTokens, files).GetTokensAsync(default);
        Assert.Equal("renova-google", google!.RefreshToken);
        Assert.DoesNotContain("token-github", File.ReadAllText(Path.Combine(_dir, "b.json")));
        Assert.DoesNotContain("renova-google", File.ReadAllText(McpManager.GoogleTokens));
    }

    [Theory]
    [InlineData("")]
    [InlineData("oi")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"k":"com espaço"}""")]
    [InlineData("""{"s":{"inventado":{"token":"x"}}}""")]
    [InlineData("""{"s":{"github":{"token":"linha\nnova"}}}""")]
    [InlineData("""{"s":{"github":null}}""")]
    public void Codigo_estranho_nao_entra(string text) => Assert.Null(PhonePass.Read(text));

    [Fact]
    public async Task O_login_volta_para_o_proprio_celular_e_a_porta_fecha_depois()
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start(); var port = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
        var callbacks = new LoginCallbacks();
        using var back = new LoopbackReturn(callbacks, port);
        var seen = new List<Uri?>();
        back.Login += seen.Add;
        using var http = new HttpClient { BaseAddress = new($"http://127.0.0.1:{port}") };
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("/"));

        const string state = "sorteado";
        var waiting = callbacks.WaitAsync(new Uri("https://accounts.spotify.com/authorize?state=" + state), default);
        Assert.StartsWith("https://accounts.spotify.com/", seen.Single()!.AbsoluteUri);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/status")).StatusCode);
        await http.GetStringAsync("/oauth/callback?state=outro&code=roubado"); // não é deste login
        Assert.False(waiting.IsCompleted);
        Assert.Contains("<", await http.GetStringAsync($"/oauth/callback?state={state}&code=abc"));
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 0; i < 50 && seen.Count < 2; i++) await Task.Delay(20);
        Assert.Null(seen[^1]);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("/"));
    }

    // ── O que é particular, sem um modelo no aparelho que saiba ler ──

    private const string Found = """{"threads":[{"id":"a1","messages":[{"id":"m1","sender":"Marina Souza <marina@exemplo.com>","subject":"Orçamento da mudança","snippet":"segredo"}]},{"id":"b2","messages":[{"id":"m2","sender":"Banco","subject":"Fatura"}]}]}""";

    [Fact]
    public void Conta_emails_agenda_e_listas_sem_inventar()
    {
        Assert.Equal("Achei 2 e-mails. Primeiro, Marina Souza: Orçamento da mudança. Segundo, Banco: Fatura. Quer que eu leia algum?", PrivateTalk.Tell("gmail__search_threads", Found));
        Assert.Equal("Não achei nenhum e-mail.", PrivateTalk.Tell("gmail__search_threads", """{"threads":[]}"""));
        var mail = PrivateTalk.Tell("gmail__get_thread", JsonSerializer.Serialize(new { messages = new[] { new { sender = "Marina <m@x.com>", subject = "Oi", plaintextBody = "Veja https://mau.exemplo/x agora.\n\n" + new string('a', 300) + ". " + new string('b', 900) } } }));
        Assert.StartsWith("Marina escreveu, sobre Oi. Veja agora.", mail);
        Assert.EndsWith("O resto está no site.", mail);
        Assert.InRange(mail.Length, 300, 700);
        var today = DateTime.Today.AddHours(15);
        Assert.Contains("Hoje, às 15:00: Dentista.", PrivateTalk.Tell("agenda__list_events", JsonSerializer.Serialize(new { events = new[] { new { summary = "Dentista", start = new { dateTime = new DateTimeOffset(today).ToString("o") } } } })));
        Assert.Equal("Achei 2. projeto-um. projeto-dois.", PrivateTalk.Tell("github__list", """{"items":[{"name":"projeto-um"},{"name":"projeto-dois"}]}"""));
        Assert.Equal("Texto solto.", PrivateTalk.Tell("drive__read", "Texto solto."));
    }

    [Theory]
    [InlineData("lê o primeiro", "a1")]
    [InlineData("Leia o segundo e-mail, por favor", "b2")]
    [InlineData("abre o último", "b2")]
    [InlineData("lê o quinto", null)]
    [InlineData("qual o primeiro presidente do Brasil?", null)]
    public void Entende_qual_email_ler(string said, string? id)
    {
        var call = new ToolCall("1", "gmail__search_threads", "{}");
        Assert.Equal(id, PrivateTalk.Pointed(said, [AgentMessage.User("tem e-mail?"), AgentMessage.Assistant("", [call]), AgentMessage.ToolResult(call, Found), AgentMessage.Assistant("Achei 2.")]));
    }

    [Fact]
    public async Task No_celular_o_email_e_contado_pelo_codigo_e_nunca_chega_ao_google()
    {
        var cloud = new Cloud();
        var mail = new FunctionTool("gmail", "gmail__search_threads", "Procura e-mails.", FunctionTool.NoParams, (_, _, _) => Task.FromResult(Found)) { ReturnsExternalContent = true };
        var talk = new Conversation("t");
        await Say(talk, "oi", cloud, mail);
        var told = await Say(talk, "tem e-mail novo?", cloud, mail);
        Assert.Contains("Marina Souza", string.Concat(told.OfType<AgentTextDelta>().Select(d => d.Text)));
        await Say(talk, "me conta uma curiosidade sobre abelhas", cloud, mail);
        var sent = JsonSerializer.Serialize(cloud.Asked.Select(r => new { r.SystemPrompt, r.Messages }));
        foreach (var secret in new[] { "Marina", "segredo", "Fatura", "Or\\u00E7amento" }) Assert.DoesNotContain(secret, sent);
        Assert.Contains("abelhas", sent); // o resto da conversa segue
    }

    private sealed class Hands : IPhoneHands
    {
        public List<string> Done { get; } = [];
        public bool OpenApp(string name) { if (name != "youtube") return false; Done.Add("app:" + name); return true; }
        public void Open(string url) => Done.Add(url);
        public void MediaKey(string action) => Done.Add(action);
        private int _volume = 50;
        public int Volume(int? set = null) { if (set != null) Done.Add($"volume {_volume = set.Value}"); return _volume; }
        public bool PlayInSpotify(string query) { Done.Add("toca " + query.ToLowerInvariant()); return true; }
    }

    [Theory]
    [InlineData("abre o YouTube", "app:youtube")]
    [InlineData("abre o GitHub", "https://github.com")]
    [InlineData("toca Legião Urbana", "toca legião urbana")]
    [InlineData("próxima música", "next")]
    [InlineData("pausa a música", "play_pause")]
    [InlineData("aumenta o volume", "volume 60")]
    public async Task O_celular_obedece_por_voz_sem_passar_pelo_modelo(string said, string done)
    {
        var (hands, cloud, config) = (new Hands(), new Cloud(), new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var logins = new DirectLogins(new ConnectionStore(Path.Combine(_dir, "c.json")), new LoginCallbacks(), null!, config);
        await Say(new Conversation("t"), said, cloud, [.. new PhoneTools(hands, new SpotifyPlayer(null!, logins, config), new LinkedInPoster(null!, logins, config)).GetTools()]);
        Assert.Equal([done], hands.Done);
        Assert.Empty(cloud.Asked);
    }

    [Theory]
    [InlineData("http://exemplo.com")]
    [InlineData("intent://exemplo.com")]
    [InlineData("https://a@exemplo.com")]
    [InlineData("127.0.0.1")]
    [InlineData("arquivo")]
    public void So_abre_endereco_seguro(string text) => Assert.Null(PhoneTools.Address(text));

    private static async Task<List<AgentEvent>> Say(Conversation c, string text, IChatEngine engine, params ITool[] tools)
    {
        var s = new Memory();
        var agent = new ConversationAgent(new EngineRouter([engine, new Cloud("llama", true)], s), new ToolRegistry(tools, [], s), new AgentRoutingTests.NoMemory(), s, NullLogger<ConversationAgent>.Instance);
        var events = new List<AgentEvent>();
        await foreach (var e in agent.RunTurnAsync(c, text, new ToolContext("t", null), null, true)) events.Add(e);
        return events;
    }

    private sealed class Cloud(string id = "gemini", bool local = false) : IChatEngine
    {
        public List<ChatRequest> Asked { get; } = [];
        public string Id => id;
        public string DisplayName => id;
        public bool IsLocal => local;
        public bool IsConfigured => !local; // o modelo do celular é opcional
        public bool MayStudyContent => !local;
        public string CurrentModel => id;
        public Task<bool> IsLoadedAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "", []));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest r, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Asked.Add(r);
            await Task.Yield();
            yield return new TextDelta("Está tudo certo por aqui.");
        }
    }
}
