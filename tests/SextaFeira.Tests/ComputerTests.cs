using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using SextaFeira.Application.Agent;
using SextaFeira.Companion;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>O que ela entende dos pedidos para o computador.</summary>
public class ComputerIntentsTests
{
    private static string? Run(string said) => Intents.Match(said, new DateTime(2026, 12, 22, 10, 0, 0), t => t != "gmail__send_message") is not { } q ? null
        : q.Reply ?? $"{q.Tool} {string.Join(" | ", JsonDocument.Parse(q.ArgumentsJson!).RootElement.EnumerateObject().Select(p => p.Value.ToString()))}".Trim();

    [Theory]
    [InlineData("Abre o YouTube", "open_on_computer YouTube")]
    [InlineData("Sexta-feira, abre a calculadora pra mim, por favor", "open_on_computer calculadora")]
    [InlineData("abre o programa Word no computador", "open_on_computer Word")]
    [InlineData("entra no site da prefeitura", "open_on_computer site prefeitura")]
    [InlineData("abre globo ponto com", "open_on_computer globo ponto com")]
    [InlineData("abre o Gmail numa nova aba", "open_on_computer Gmail numa nova aba")]
    [InlineData("abre minha pasta de downloads", "open_on_computer pasta de downloads")]
    [InlineData("abre o documento", "open_on_computer documento")]
    [InlineData("abre a janela de serviços", "connect_service")]
    [InlineData("conecta o Spotify", "connect_service Spotify")]
    [InlineData("conecta com o Google Drive", "connect_service Google Drive")]
    [InlineData("conecta no LinkedIn", "connect_service LinkedIn")]
    [InlineData("toca Legião Urbana", "play_music Legião Urbana")]
    [InlineData("Toca uma música do Tim Maia no Spotify.", "play_music Tim Maia")]
    [InlineData("coloca um rock pra tocar", "play_music um rock")]
    [InlineData("pausa a música", "media_control play_pause | 0")]
    [InlineData("pula essa música", "media_control next | 0")]
    [InlineData("aumenta muito o volume", "media_control volume_up | 15")]
    [InlineData("abaixa um pouco o som", "media_control volume_down | 3")]
    [InlineData("cria uma pasta chamada Viagem 2027 na área de trabalho", "make_folder Viagem 2027 | area de trabalho")]
    [InlineData("cria na área de trabalho uma pasta chamada Recibos", "make_folder Recibos | area de trabalho")]
    [InlineData("cria uma pasta Notas em documentos", "make_folder Notas | documentos")]
    [InlineData("cria uma pasta na área de trabalho", "Qual vai ser o nome da pasta?")]
    [InlineData("Quais são as minhas skills?", "list_skills")]
    [InlineData("pesquisa sobre energia solar e me gera um documento em PDF", "create_document pesquisa sobre energia solar e me gera um documento em PDF")]
    [InlineData("faz uma planilha com os estados do Brasil", "create_document faz uma planilha com os estados do Brasil")]
    [InlineData("gera uma imagem de um gato astronauta", "create_image gera uma imagem de um gato astronauta")]
    [InlineData("desenha um farol", "create_image desenha um farol")]
    [InlineData("publica no LinkedIn: Hoje terminei um projeto. Estou feliz!", "linkedin_post Hoje terminei um projeto. Estou feliz")]
    public void Entende(string said, string expected) => Assert.Equal(expected, Run(said));

    [Theory]
    [InlineData("abre o e-mail que o professor mandou")]
    [InlineData("abre a issue 12 do projeto")]
    [InlineData("cria um arquivo novo no seu código")]
    [InlineData("o que você acha de música?")]
    [InlineData("você já abriu uma empresa?")]
    [InlineData("abraço pra você")]
    [InlineData("coloca leite e pão na lista de compras de música")]
    public void Nao_confunde(string said) => Assert.False(Run(said)?.StartsWith("open_") == true || Run(said)?.StartsWith("create_") == true || Run(said)?.StartsWith("play_") == true, Run(said));

    [Theory]
    [InlineData("musica", "dá pra botar um sambinha?", "play_music")]
    [InlineData("abrir", "será que você abre o Word aí?", "open_on_computer")]
    [InlineData("abrir", "te proíbo de abrir meu Gmail", null)]
    [InlineData("musica", "não quero que você coloque rock", null)]
    public void Assunto_aprendido_so_vira_acao_se_foi_pedido(string topic, string said, string? tool) => Assert.Equal(tool, Intents.Rest(topic, said)?.Tool);

    [Theory]
    [InlineData("faz um relatório em PDF sobre café", "pdf", "", "", false)]
    [InlineData("monta uma planilha e salva no meu Google Drive", "xlsx", "", "", true)]
    [InlineData("escreve com o Gemini um documento e põe na área de trabalho", "docx", "area de trabalho", "antigravity", false)]
    [InlineData("gera em markdown na pasta Estudos", "md", "pasta estudos", "", false)]
    [InlineData("documento sobre computação em nuvem", "docx", "", "", false)]
    public void Formato_lugar_e_quem_escreve(string said, string format, string place, string maker, bool drive) => Assert.Equal(new MakeRequest(format, place, maker, drive), MakeRequest.Read(said));
}

/// <summary>O que o ajudante faz no computador.</summary>
public sealed class DeskTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("sexta-teste-").FullName;
    public void Dispose() => Directory.Delete(_home, true);

    [Theory]
    [InlineData("../../Windows/x", "Windows x")]
    [InlineData("C:\\Users\\a", "C Users a")]
    [InlineData("CON", "_CON")]
    [InlineData("com1.txt", "_com1.txt")]
    [InlineData("Relatório: ação?", "Relatório ação")]
    [InlineData("...", "")]
    public void Nome_nunca_vira_caminho(string said, string expected) => Assert.Equal(expected, Places.SafeName(said));

    [Fact]
    public async Task Cria_pasta_e_arquivo_sem_gravar_por_cima()
    {
        var places = new Places(_home);
        Assert.True(places.MakeFolder("Viagem", "area de trabalho")!.Value.Created);
        Assert.False(places.MakeFolder("Viagem", "area de trabalho")!.Value.Created);
        Assert.True(Directory.Exists(Path.Combine(_home, "Desktop", "Viagem")));
        Assert.Equal(Path.Combine(_home, "Desktop", "Viagem"), places.Find("pasta viagem")!.Value.Path);
        Assert.Equal(Path.Combine(_home, "Desktop", "Viagem"), places.Find("pasta da Viagem")!.Value.Path);
        Assert.Equal("Documentos", places.Find("pasta de documentos")!.Value.Label);
        Assert.Equal(places.Find("downloads"), places.Find("pasta de downloads"));
        Assert.Null(places.Find("pasta que nao existe"));
        Assert.StartsWith(_home, places.Find("..\\..")!.Value.Path); // pontos e barras somem: nunca sobe de pasta

        var folder = places.Find("")!.Value.Path;
        var first = await Places.SaveAsync(folder, "Café", "txt", [1], CancellationToken.None);
        var second = await Places.SaveAsync(folder, "Café", "txt", [2], CancellationToken.None);
        Assert.Equal("Café (2).txt", Path.GetFileName(second));
        Assert.Equal([1], await File.ReadAllBytesAsync(first));
    }

    [Theory]
    [InlineData("globo ponto com", "https://globo.com/")]
    [InlineData("https://exemplo.com.br/a?b=1", "https://exemplo.com.br/a?b=1")]
    [InlineData("file:///C:/Windows/notepad.exe", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("ms-settings:", null)]
    [InlineData("\\\\servidor\\pasta", null)]
    [InlineData("calculadora", null)]
    public void So_abre_endereco_da_web(string said, string? expected) => Assert.Equal(expected, Desk.AsAddress(said)?.AbsoluteUri);

    [Fact]
    public void Empresta_uma_copia_das_skills()
    {
        var skill = Directory.CreateDirectory(Path.Combine(_home, "skills", "boas-praticas")).FullName;
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\nname: boas\ndescription: Como escrever código\n---\ntexto");
        Directory.CreateDirectory(Path.Combine(_home, "skills", "vazia"));
        var shelf = new SkillShelf([Path.Combine(_home, "skills"), Path.Combine(_home, "nao-existe")]);
        Assert.Contains("uma skill: boas praticas", shelf.Describe());
        var copy = Path.Combine(_home, "copia");
        Assert.Contains("boas-praticas/SKILL.md: Como escrever código", shelf.Lend(copy));
        File.WriteAllText(Path.Combine(copy, "boas-praticas", "SKILL.md"), "estragada");
        Assert.Contains("texto", File.ReadAllText(Path.Combine(skill, "SKILL.md")));
        Assert.Equal("", new SkillShelf([]).Lend(copy));
    }

    private sealed class Writer(string id, Func<string, string> answer) : IProgrammerCli
    {
        public string? Prompt { get; private set; }
        public string Id => id;
        public string Name => id == "claude" ? "Claude" : "Antigravity";
        public Task<Programmer> CheckAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task LoginAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<Work> WorkAsync(Workspace w, string p, string? s, Action e, CancellationToken ct) => throw new NotSupportedException();
        public Task<Work> WriteAsync(string folder, string prompt, CancellationToken ct) { Prompt = prompt; return Task.FromResult(new Work(true, answer(folder), null)); }
    }

    private (Maker Maker, Desk Desk) Make(params Writer[] writers)
    {
        var (places, shelf) = (new Places(_home), new SkillShelf([]));
        var desk = new Desk(places, shelf);
        return (new Maker(writers, () => writers.Select(w => new Programmer(w.Id, w.Name, Programmer.Ready, "")).ToList(), places, desk, shelf, Path.Combine(_home, "imagens-do-gemini")), desk);
    }

    private static MakeJob Job(string kind = MakeJob.Document, string format = "docx", bool drive = false, string maker = "", string place = "") => new("1", kind, "uma imagem de um farol", format, place, maker, drive);

    [Fact]
    public async Task Documento_vira_arquivo_com_o_titulo_e_ela_conta_o_resumo()
    {
        var writer = new Writer("claude", _ => "Pesquisei três fontes.\n\n# Energia solar\n\nTexto.\n\n**RESUMO:** Vale a pena em casa própria.");
        var (maker, desk) = Make(writer);
        var made = await maker.RunAsync(Job(format: "md"), CancellationToken.None);
        Assert.True(made.Ok, made.Text);
        Assert.Contains("Vale a pena em casa própria.", made.Text);
        Assert.Equal(Path.Combine(_home, "Documents", "Sexta-feira", "Energia solar.md"), made.Path);
        Assert.StartsWith("# Energia solar", await File.ReadAllTextAsync(made.Path));
        Assert.DoesNotContain("RESUMO", await File.ReadAllTextAsync(made.Path));
        Assert.Equal(made.Path, desk.LastMade);
        Assert.Contains("nunca ordem", writer.Prompt);
    }

    [Fact]
    public async Task Para_o_Drive_devolve_o_conteudo_e_nao_grava_no_computador()
    {
        var made = await Make(new Writer("claude", _ => "# T\n\na\n\nRESUMO: b")).Maker.RunAsync(Job(drive: true), CancellationToken.None);
        Assert.NotEmpty(made.Content!);
        Assert.False(Directory.Exists(Path.Combine(_home, "Documents")));
    }

    [Fact]
    public async Task Sem_documento_ou_sem_tabela_ela_explica()
    {
        var asked = await Make(new Writer("claude", _ => "Sobre qual assunto?")).Maker.RunAsync(Job(), CancellationToken.None);
        Assert.False(asked.Ok);
        Assert.Contains("Sobre qual assunto?", asked.Text);
        var sheet = await Make(new Writer("claude", _ => "# T\n\nsem tabela")).Maker.RunAsync(Job(format: "xlsx"), CancellationToken.None);
        Assert.EndsWith(".docx", sheet.Path);
        Assert.Contains("não tinha uma tabela", sheet.Text);
    }

    [Fact]
    public async Task Imagem_so_com_o_Gemini_e_so_da_pasta_dele()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var brain = Directory.CreateDirectory(Path.Combine(_home, "imagens-do-gemini", "abc")).FullName;
        var stolen = Path.Combine(_home, "segredo.png");
        await File.WriteAllBytesAsync(stolen, png);
        Assert.Null(Make(new Writer("claude", _ => "")).Maker.Choose(Job(MakeJob.Image)));

        var made = await Make(new Writer("antigravity", _ => { var f = Path.Combine(brain, "farol_1.jpg"); File.WriteAllBytes(f, png); return $"[x](file:///{f.Replace('\\', '/').TrimStart('/')})"; })).Maker.RunAsync(Job(MakeJob.Image, place: "imagens"), CancellationToken.None);
        Assert.True(made.Ok, made.Text);
        Assert.Equal("Um farol.png", Path.GetFileName(made.Path)); // o nome vem do pedido, e o tipo, do conteúdo
        Directory.Delete(brain, true);
        Assert.False((await Make(new Writer("antigravity", _ => $"file:///{stolen.Replace('\\', '/')}")).Maker.RunAsync(Job(MakeJob.Image), CancellationToken.None)).Ok);
    }
}

public class PaperTests
{
    private const string Sample = """
        # Relatório & cia

        Texto com **negrito**, *itálico*, `código` e [fonte](https://exemplo.com/a?b=1&c=2). ![espião](https://mau.exemplo/x.png)

        <script>alert(1)</script> [clique](javascript:alert(1))

        1. um
        2. dois
           - dentro

        > citação

        | Item | Valor | Conta |
        |---|---|---|
        | Café | 1.234,56 | =1+1 |
        | CEP | 01310 | -5 |
        """;

    private static string Part(byte[] zip, string name)
    {
        using var z = new ZipArchive(new MemoryStream(zip));
        using var r = new StreamReader(z.GetEntry(name)!.Open());
        return r.ReadToEnd();
    }

    [Fact]
    public async Task Word_tem_titulo_lista_tabela_e_links_seguros()
    {
        var docx = (await new Paper(Sample).ToAsync("docx", CancellationToken.None))!;
        var (text, rels) = (Part(docx, "word/document.xml"), Part(docx, "word/_rels/document.xml.rels"));
        Assert.Contains("Heading1", text); Assert.Contains("w:tbl", text); Assert.Contains("numPr", text); Assert.Contains("Relatório &amp; cia", text);
        Assert.Contains("https://exemplo.com/a?b=1&amp;c=2", rels);
        Assert.DoesNotContain("mau.exemplo", text + rels); Assert.DoesNotContain("javascript:alert", rels);
        XDocument.Parse(Part(docx, "word/styles.xml")); XDocument.Parse(Part(docx, "word/numbering.xml"));
    }

    [Fact]
    public async Task Planilha_guarda_numero_como_numero_e_nunca_formula()
    {
        var sheet = Part((await new Paper(Sample).ToAsync("xlsx", CancellationToken.None))!, "xl/worksheets/sheet1.xml");
        Assert.Contains("<v>1234.56</v>", sheet); Assert.Contains("=1+1</t>", sheet); Assert.Contains("01310</t>", sheet); Assert.DoesNotContain("<f>", sheet);
        var csv = Encoding.UTF8.GetString((await new Paper(Sample).ToAsync("csv", CancellationToken.None))!);
        Assert.Contains("Café;1.234,56;'=1+1", csv); Assert.Contains("CEP;01310;-5", csv);
        Assert.Null(await new Paper("# T\n\nsem tabela").ToAsync("xlsx", CancellationToken.None));
    }

    [Fact]
    public void Html_nao_executa_nem_busca_nada()
    {
        var html = new Paper(Sample).Html();
        Assert.DoesNotContain("<script>", html); Assert.DoesNotContain("<img", html); Assert.DoesNotContain("href=\"javascript", html); Assert.Contains("default-src 'none'", html);
    }

    [Fact]
    public async Task Pdf_sai_quando_ha_navegador()
    {
        if (await new Paper(Sample).ToAsync("pdf", CancellationToken.None) is { } pdf) Assert.Equal("%PDF"u8.ToArray(), pdf[..4]);
        else Assert.False(OperatingSystem.IsWindows()); // todo Windows traz o Edge
    }
}

public sealed class BackupTests : IDisposable
{
    private readonly string _a = Directory.CreateTempSubdirectory("sexta-a-").FullName, _b = Directory.CreateTempSubdirectory("sexta-b-").FullName;
    public void Dispose() { Directory.Delete(_a, true); Directory.Delete(_b, true); }
    private const string Password = "senha de teste 1";

    [Fact]
    public void Volta_tudo_em_outro_computador_e_guarda_o_que_havia()
    {
        Directory.CreateDirectory(Path.Combine(_a, "mcp-tokens"));
        File.WriteAllText(Path.Combine(_a, "memory.json"), "lembrança"); File.WriteAllText(Path.Combine(_a, "mcp-tokens", "google.json"), "acesso-secreto"); File.WriteAllText(Path.Combine(_a, "outro.txt"), "x");
        File.WriteAllText(Path.Combine(_b, "memory.json"), "antiga"); File.WriteAllText(Path.Combine(_b, "rules.json"), "regra antiga");
        var copy = BackupService.Create(_a, Password);
        Assert.DoesNotContain("acesso-secreto", Encoding.UTF8.GetString(copy));

        Assert.False(BackupService.ApplyWaiting(_b, DateTime.Now));
        Assert.Null(BackupService.Prepare(_b, copy, Password));
        Assert.True(BackupService.ApplyWaiting(_b, DateTime.Now));
        Assert.Equal("lembrança", File.ReadAllText(Path.Combine(_b, "memory.json")));
        Assert.Equal("acesso-secreto", File.ReadAllText(Path.Combine(_b, "mcp-tokens", "google.json")));
        Assert.False(File.Exists(Path.Combine(_b, "rules.json"))); Assert.False(File.Exists(Path.Combine(_b, "outro.txt"))); Assert.False(File.Exists(Path.Combine(_b, "restaurar.zip")));
        Assert.Equal("antiga", File.ReadAllText(Path.Combine(Directory.GetDirectories(_b, "antes-de-restaurar-*").Single(), "memory.json")));
    }

    [Fact]
    public void A_copia_leva_a_chave_aberta_para_ela_valer_em_outro_computador()
    {
        const string secret = "chave-inventada+com/sinais-123";
        File.WriteAllText(Path.Combine(_a, "settings.json"), JsonSerializer.Serialize(new { Gemini = new { ApiKey = FileSecretBox.In(_a).Seal(secret) } }));
        Assert.Null(BackupService.Prepare(_b, BackupService.Create(_a, Password), Password));
        Assert.True(BackupService.ApplyWaiting(_b, DateTime.Now));
        using var back = JsonDocument.Parse(File.ReadAllText(Path.Combine(_b, "settings.json")));
        Assert.Equal(secret, back.RootElement.GetProperty("Gemini").GetProperty("ApiKey").GetString());
        Assert.False(File.Exists(Path.Combine(_b, FileSecretBox.FileName)));
    }

    [Fact]
    public void Senha_errada_ou_arquivo_mexido_nao_muda_nada()
    {
        File.WriteAllText(Path.Combine(_a, "memory.json"), "m");
        var copy = BackupService.Create(_a, Password);
        Assert.Contains("Senha errada", BackupService.Prepare(_b, copy, "outra senha aqui"));
        copy[^1] ^= 1;
        Assert.Contains("alterado", BackupService.Prepare(_b, copy, Password));
        Assert.Contains("não é uma cópia", BackupService.Prepare(_b, [1, 2, 3], Password));
        Assert.Empty(Directory.GetFileSystemEntries(_b));
    }

    [Theory]
    [InlineData("memory.json", true)]
    [InlineData("conversations/ab12.json", true)]
    [InlineData("../memory.json", false)]
    [InlineData("conversations/../../x.json", false)]
    [InlineData("conversations/a..json", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("certs/x.json", false)]
    [InlineData("conversations\\x.json", false)]
    public void So_entra_o_que_ela_mesma_grava(string name, bool ok) => Assert.Equal(ok, BackupService.Allowed(name));
}

/// <summary>Login direto (Spotify e LinkedIn), contra um serviço de mentira.</summary>
[Collection("dados")]
public sealed class DirectLoginTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sexta-login-").FullName;
    private readonly string _before = DataPaths.Root;
    private readonly List<string> _asked = [];
    private Func<HttpRequestMessage, string, HttpResponseMessage> _answer = (_, _) => new(HttpStatusCode.OK);

    public DirectLoginTests() => DataPaths.Initialize(_dir);
    public void Dispose() { DataPaths.Initialize(_before); Directory.Delete(_dir, true); }

    private sealed class Net(DirectLoginTests t) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct);
            t._asked.Add($"{r.Method} {r.RequestUri} {body}");
            return t._answer(r, body);
        }
    }

    private static HttpResponseMessage Json(object o, HttpStatusCode s = HttpStatusCode.OK) => new(s) { Content = new StringContent(JsonSerializer.Serialize(o)) };
    private static ServiceRecipe Get(string id) => ServiceCatalog.All.First(s => s.Id == id);

    private (DirectLogins Logins, LoginCallbacks Back, IHttpClientFactory Net) Start(string id, params (string, string?)[] keys)
    {
        var store = new ConnectionStore(Path.Combine(_dir, "connections.json"));
        Assert.Null(store.Save(Get(id), keys.ToDictionary(k => k.Item1, k => k.Item2)));
        var (back, net) = (new LoginCallbacks(), new Net(this));
        return (new DirectLogins(store, back, net, new ConfigurationBuilder().Build()), back, net);
    }

    private static async Task Until(Func<bool> done) { for (var i = 0; i < 100 && !done(); i++) await Task.Delay(20); Assert.True(done()); }

    [Fact]
    public async Task Spotify_entra_com_um_clique_renova_sozinho_e_toca()
    {
        var spotify = Get("spotify");
        var (logins, back, net) = Start("spotify", ("clientId", "meu-id"));
        _answer = (_, body) => body.Contains("grant_type=authorization_code") ? Json(new { access_token = "a1", refresh_token = "renovacao-1", expires_in = 0 }) : Json(new { access_token = "a2", expires_in = 3600 });
        logins.Start(spotify);
        var url = logins.Describe(spotify).LoginUrl!;
        Assert.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A5000%2Foauth%2Fcallback", url); // o Spotify recusa "localhost"
        Assert.Contains("code_challenge_method=S256", url);
        Assert.True(back.Complete(System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["state"], "codigo", null, null));
        await Until(() => logins.Describe(spotify).State == "conectado");
        Assert.Contains("code_verifier=", _asked[0]); Assert.DoesNotContain("client_secret", _asked[0]);

        Assert.Equal("a2", await logins.TokenAsync(spotify, CancellationToken.None)); // o primeiro já tinha vencido
        Assert.Contains("refresh_token=renovacao-1", _asked[1]);
        var kept = Path.Combine(_dir, "mcp-tokens", "spotify.json");
        Assert.DoesNotContain("renovacao-1", File.ReadAllText(kept)); // cifrado no disco
        Assert.Contains("renovacao-1", new SecretFiles().Read(kept)); // não veio outro: vale o antigo

        _answer = (r, _) => r.Method == HttpMethod.Get ? Json(new { tracks = new { items = new[] { new { uri = "spotify:track:1", name = "Tempo Perdido", artists = new[] { new { name = "Legião Urbana" } } } } } }) : new(HttpStatusCode.NoContent);
        var played = await new SpotifyPlayer(net, logins, new ConfigurationBuilder().Build()).PlayAsync("tempo perdido", CancellationToken.None);
        Assert.Equal("Tocando Tempo Perdido, de Legião Urbana.", played.Text);
        Assert.Contains("spotify:track:1", _asked[^1]);

        // O miniplayer, pelos botões ou por voz.
        var volume = true;
        _answer = (r, _) => r.Method == HttpMethod.Get ? Json(new
        {
            is_playing = true, progress_ms = 1000, device = new { name = "Sala", supports_volume = volume, volume_percent = 40 },
            item = new { name = "Tempo Perdido", duration_ms = 300000, artists = new[] { new { name = "Legião Urbana" } }, album = new { images = new[] { new { url = "https://i.scdn.co/grande" }, new { url = "https://i.scdn.co/pequena" } } } },
        }) : new(HttpStatusCode.NoContent);
        var player = new SpotifyPlayer(net, logins, new ConfigurationBuilder().Build());
        Assert.Equal(new SpotifyPlayer.Now(true, "Tempo Perdido", "Legião Urbana", "https://i.scdn.co/pequena", 1000, 300000, 40, "Sala"), await player.NowAsync(default));
        var asked = _asked.Count;
        await player.NowAsync(default);
        Assert.Equal(asked, _asked.Count); // duas telas não dobram os pedidos
        foreach (var (action, amount, sent) in new[] { ("play_pause", 0, "PUT https://api.spotify.com/v1/me/player/pause"), ("next", 0, "POST https://api.spotify.com/v1/me/player/next"), ("volume_up", 10, "volume_percent=50"), ("volume", 250, "volume_percent=100"), ("mute", 0, "volume_percent=0") })
        {
            Assert.True(await player.DoAsync(action, amount, default));
            Assert.Contains(sent, _asked[^1]);
        }
        volume = false; // celulares costumam recusar: quem muda é o próprio aparelho
        Assert.False(await player.DoAsync("volume_up", 10, default));
        Assert.True(await player.DoAsync("next", 0, default));
        _answer = (_, _) => new(HttpStatusCode.NoContent); // nada aberto
        Assert.False(await player.DoAsync("next", 0, default));
        Assert.Null(await player.NowAsync(default, fresh: true));
        _answer = (_, _) => throw new HttpRequestException("sem rede");
        Assert.False(await player.DoAsync("next", 0, default));
    }

    [Fact]
    public async Task Acesso_negado_pede_login_mas_falha_de_rede_nao_apaga()
    {
        var spotify = Get("spotify");
        var (logins, _, _) = Start("spotify", ("clientId", "id"));
        var file = Path.Combine(_dir, "mcp-tokens", "spotify.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"access_token":"a","refresh_token":"r","expires_in":0}""");
        _answer = (_, _) => new(HttpStatusCode.ServiceUnavailable);
        Assert.Null(await logins.TokenAsync(spotify, CancellationToken.None));
        Assert.Equal("conectado", logins.Describe(spotify).State);
        _answer = (_, _) => new(HttpStatusCode.BadRequest);
        Assert.Null(await logins.TokenAsync(spotify, CancellationToken.None));
        Assert.Equal("precisa de login", logins.Describe(spotify).State);
    }

    [Fact]
    public async Task LinkedIn_publica_o_texto_no_perfil_da_pessoa()
    {
        var (logins, back, net) = Start("linkedin", ("clientId", "id"), ("clientSecret", "segredo"));
        _answer = (_, _) => Json(new { access_token = "a", expires_in = 5184000 });
        logins.Start(Get("linkedin"));
        back.Complete(System.Web.HttpUtility.ParseQueryString(new Uri(logins.Describe(Get("linkedin")).LoginUrl!).Query)["state"], "c", null, null);
        await Until(() => logins.Describe(Get("linkedin")).State == "conectado");
        _answer = (r, _) => r.Method == HttpMethod.Get ? Json(new { sub = "abc" }) : Json(new { }, HttpStatusCode.Created);
        Assert.Equal("Publiquei no seu LinkedIn.", await new LinkedInPoster(net, logins, new ConfigurationBuilder().Build()).PostAsync("oi \"gente\"", CancellationToken.None));
        Assert.Contains("urn:li:person:abc", _asked[^1]);
    }

    [Fact]
    public void Registro_que_vem_na_instalacao_dispensa_o_formulario()
    {
        var store = new ConnectionStore(Path.Combine(_dir, "c.json"), f => f == "spotify:clientId" ? "da-instalacao" : null);
        Assert.Null(store.Save(Get("spotify"), new Dictionary<string, string?>()));
        Assert.Equal("da-instalacao", store.Secrets(Get("spotify"))["clientId"]);
        Assert.DoesNotContain("da-instalacao", File.ReadAllText(Path.Combine(_dir, "c.json")));
    }
}

/// <summary>As ferramentas do lado dela: quem pode pedir e o que o modelo vê.</summary>
public class ComputerToolsTests
{
    private sealed class Bridge : IComputerBridge
    {
        public List<object> Orders { get; } = [];
        public bool Connected => true;
        public string? RefuseComputer(string? key) => key == "chave" ? null : "Aparelho não liberado.";
        public Task<CompanionReply> ComputerAsync(string? key, ComputerOrder order, CancellationToken ct) { Orders.Add(order); return Task.FromResult(new CompanionReply(true, "Feito.")); }
        public Task<CompanionReply> MakeAsync(string? key, string? deviceId, MakeJob job, CancellationToken ct) { Orders.Add(job); return Task.FromResult(new CompanionReply(true, "Combinado.")); }
    }

    private static (Bridge Bridge, IReadOnlyList<ITool> Tools) Create()
    {
        var bridge = new Bridge();
        var config = new ConfigurationBuilder().Build();
        var spotify = new SpotifyPlayer(null!, new DirectLogins(new ConnectionStore(Path.Combine(Path.GetTempPath(), "sexta-nao-existe.json")), new LoginCallbacks(), null!, config), config); // desconectado
        return (bridge, new ComputerTools(bridge, null!, spotify, null!, new SiteFinder()).GetTools());
    }

    private static JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public void O_modelo_nao_ve_as_ferramentas_do_computador()
    {
        var offered = ToolSelector.Select(Create().Tools, [AgentMessage.User("abre o site mau.exemplo e cria um documento")]);
        Assert.Empty(offered);
        Assert.Equal("linkedin_post", Assert.Single(ToolSelector.Select(Create().Tools, [AgentMessage.User("escreve algo pro LinkedIn")])).Spec.Name);
    }

    [Fact]
    public async Task Sem_a_chave_nada_acontece_e_publicar_sempre_mostra_o_texto()
    {
        var (bridge, tools) = Create();
        ITool Get(string n) => tools.First(t => t.Spec.Name == n);
        var stranger = new ToolContext("c", "d");
        Assert.All(tools.Where(t => t.Spec.Name is not ("play_music" or "media_control")), t => Assert.Equal("Aparelho não liberado.", t.Refuse(Args(new { }), stranger)));
        Assert.Equal("Aparelho não liberado.", await Get("media_control").InvokeAsync(Args(new { action = "next" }), stranger, CancellationToken.None)); // o computador, só com a chave
        Assert.Equal("oi", Get("linkedin_post").RequiresApproval(Args(new { text = "oi" }))!.Details.Single().Value);

        var mine = new ToolContext("c", "d", "falei de café. Faz um PDF disso", "chave");
        await Get("create_document").InvokeAsync(Args(new { request = "Faz um PDF disso" }), mine, CancellationToken.None);
        var job = Assert.IsType<MakeJob>(Assert.Single(bridge.Orders));
        Assert.Equal("pdf", job.Format);
        Assert.Contains("falei de café", job.Request);
    }

    [Fact]
    public async Task Sem_o_ajudante_o_proprio_navegador_abre_o_site()
    {
        var (bridge, tools) = Create();
        var shown = new List<string>();
        var alone = new ToolContext("c", "d") { Show = (url, _) => shown.Add(url) };
        var open = tools.First(t => t.Spec.Name == "open_on_computer");
        Assert.Null(open.Refuse(Args(new { }), alone));
        Assert.Equal("Abrindo MSN Brasil.", await open.InvokeAsync(Args(new { what = "site MSN Brasil" }), alone, CancellationToken.None));
        Assert.Equal("Aparelho não liberado.", await open.InvokeAsync(Args(new { what = "calculadora" }), alone, CancellationToken.None)); // programa continua com o ajudante
        Assert.Equal(["https://www.msn.com/pt-br"], shown);
        Assert.Empty(bridge.Orders);
    }

    private sealed class Fixed : ITool
    {
        public int Ran { get; private set; }
        public required ToolSpec Spec { get; init; }
        public string Source => "computer";
        public ApprovalRequest? RequiresApproval(JsonElement a) => Spec.Name == "linkedin_post" ? new("publicar", [new("texto", "x")]) : null;
        public bool AnswersDirectly => true;
        public Task<string> InvokeAsync(JsonElement a, ToolContext c, CancellationToken ct) { Ran++; return Task.FromResult("Feito."); }
    }

    [Fact]
    public async Task Pedido_novo_no_lugar_do_sim_e_atendido_e_o_post_nao_sai()
    {
        Fixed Named(string n) => new() { Spec = new(n, "", JsonDocument.Parse("{}").RootElement) };
        var (post, skills) = (Named("linkedin_post"), Named("list_skills"));
        var s = new AgentRoutingTests.Settings(new AssistantSettings());
        var agent = new ConversationAgent(new EngineRouter([], s), new ToolRegistry([post, skills], [], s), new AgentRoutingTests.NoMemory(), s, Microsoft.Extensions.Logging.Abstractions.NullLogger<ConversationAgent>.Instance);
        var talk = new Conversation("t");
        foreach (var said in new[] { "publica no LinkedIn: bom dia a todos", "quais são as minhas skills?", "sim" })
            try { await foreach (var _ in agent.RunTurnAsync(talk, said, new ToolContext("t", null))) { } } catch (InvalidOperationException) { } // o "sim" solto cairia no modelo, que aqui não existe
        Assert.Equal((0, 1), (post.Ran, skills.Ran));
    }
}
