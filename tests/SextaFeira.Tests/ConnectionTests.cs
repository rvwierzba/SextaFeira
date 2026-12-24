using System.Text.Json;
using SextaFeira.Infrastructure.Mcp;
using Xunit;

namespace SextaFeira.Tests;

[Collection("dados")] // a cifra usa a pasta de dados, que outros testes trocam
public class ConnectionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sexta-conn").FullName;
    private ConnectionStore Store => new(Path.Combine(_dir, "connections.json"));
    private static ServiceRecipe Get(string id) => ServiceCatalog.All.Single(s => s.Id == id);
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Reply(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(response);
    }

    [Fact]
    public async Task Corrige_os_dois_desvios_do_login_do_google()
    {
        var refused = new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized);
        refused.Headers.TryAddWithoutValidation("WWW-Authenticate", "Bearer resource_metadata=\"https://g/errado\"");
        var a = await new HttpClient(new GoogleLoginHandler(new Reply(refused))).GetAsync("https://g/mcp/v1");
        Assert.Equal("Bearer", a.Headers.WwwAuthenticate.Single().ToString());

        var doc = new HttpResponseMessage { Content = new StringContent("""{"authorization_servers":["https://accounts.google.com/"]}""") };
        var b = await new HttpClient(new GoogleLoginHandler(new Reply(doc))).GetStringAsync("https://g/.well-known/oauth-protected-resource/mcp/v1");
        Assert.Equal("""{"authorization_servers":["https://accounts.google.com"]}""", b);
    }

    [Theory]
    [InlineData("meu Gmail principal", "gmail")]
    [InlineData("e-mail", "gmail")]
    [InlineData("Google Calendário", "agenda")]
    [InlineData("Git Hub", "github")]
    [InlineData("Spotify", "spotify")]
    [InlineData("Google Drive", "drive")]
    [InlineData("Deezer", null)]
    [InlineData("", null)]
    public void Entende_o_nome_falado(string spoken, string? id) => Assert.Equal(id, ServiceCatalog.Find(spoken)?.Id);

    [Fact]
    public void Gmail_pede_so_leitura_e_todo_servico_usa_https()
    {
        Assert.Equal(["https://www.googleapis.com/auth/gmail.readonly"], Get("gmail").ToConfig(new Dictionary<string, string>()).Scopes!);
        Assert.All(ServiceCatalog.All.Where(s => !s.Own), s => Assert.StartsWith("https://", s.Direct?.TokenUrl ?? s.Url));
        Assert.All(ServiceCatalog.All.Where(s => s.Group == "google"), s => Assert.NotEmpty(s.Scopes!)); // sem isto pediria acesso total
    }

    [Fact]
    public void Google_se_cadastra_uma_vez_e_o_registro_sobrevive_a_desconectar()
    {
        Assert.Equal("ID do cliente", Store.Save(Get("gmail"), new Dictionary<string, string?>()));
        Assert.Empty(Store.Connected());
        Assert.Null(Store.Save(Get("gmail"), new Dictionary<string, string?> { ["clientId"] = " id ", ["clientSecret"] = "s" }));
        Assert.Null(Store.Save(Get("agenda"), new Dictionary<string, string?> { ["clientId"] = "" }));
        Store.Remove(Get("gmail"));
        Assert.Equal("id", Store.Secrets(Get("agenda"))["clientId"]);
        Store.Remove(Get("agenda"));
        Assert.Equal("id", Store.Secrets(Get("agenda"))["clientId"]); // entrar de novo continua sendo um clique
        Store.Save(Get("github"), new Dictionary<string, string?> { ["token"] = "t" });
        Store.Remove(Get("github"));
        Assert.Empty(Store.Secrets(Get("github"))); // um token é o próprio acesso
    }

    [Fact]
    public void Chave_com_quebra_de_linha_e_recusada() =>
        Assert.Equal("Token", Store.Save(Get("github"), new Dictionary<string, string?> { ["token"] = "a\r\nX-Outro: b" }));

    [Fact]
    public async Task Login_so_aceita_o_retorno_que_ela_mesma_abriu()
    {
        var logins = new LoginCallbacks();
        var waiting = logins.WaitAsync(new Uri("https://x.com/a?state=certo"), CancellationToken.None);
        Assert.False(logins.Complete("outro", "c", null, null));
        Assert.True(logins.Complete("certo", "c", "https://x.com", null));
        Assert.Equal("c", (await waiting).Code);
        Assert.False(logins.Complete("certo", "de-novo", null, null));
    }

    [Fact]
    public async Task Login_recusado_explica()
    {
        var logins = new LoginCallbacks();
        var waiting = logins.WaitAsync(new Uri("https://x.com/a?state=s"), CancellationToken.None);
        logins.Complete("s", null, null, "access_denied");
        Assert.Contains("recusado", (await Assert.ThrowsAsync<InvalidOperationException>(() => waiting)).Message);
    }
}
