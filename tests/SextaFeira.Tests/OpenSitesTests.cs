using System.Net;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Tools;
using Xunit;

namespace SextaFeira.Tests;

public class OpenSitesTests
{
    [Theory]
    [InlineData("abre o site do MSN Brasil", "site MSN Brasil")]
    [InlineData("abre a página do MSN", "site MSN")]
    [InlineData("abre uma página da web do MSN", "site MSN")]
    [InlineData("abre o navegador e entra no MSN Brasil", "MSN Brasil")]
    [InlineData("abre o navegador e abre o site do MSN", "site MSN")]
    [InlineData("eu quero que você abra o site do MSN Brasil", "site MSN Brasil")]
    [InlineData("eu tô pedindo pra você abrir o site do MSN Brasil", "site MSN Brasil")]
    [InlineData("é pra você abrir o site do MSN", "site MSN")]
    [InlineData("quero ver o site do UOL", "site UOL")]
    [InlineData("quero entrar no site do Banco do Brasil", "site Banco do Brasil")]
    [InlineData("me leva pro site da Receita Federal", "site Receita Federal")]
    [InlineData("abre o MSN no Chrome", "MSN")]
    [InlineData("abre as configurações do celular", "configurações")]
    [InlineData("abre o Chrome", "Chrome")]
    [InlineData("abre o YouTube", "YouTube")]
    public void Entende_de_varios_jeitos_que_e_para_abrir(string said, string what) =>
        Assert.Equal(what, Arg(said, "what"));

    [Theory]
    [InlineData("abre o YouTube e procura receita de bolo", "https://www.youtube.com/results?search_query=receita%20de%20bolo")]
    [InlineData("procura receita de bolo no YouTube", "https://www.youtube.com/results?search_query=receita%20de%20bolo")]
    [InlineData("como eu chego em Joinville", "https://www.google.com/maps/dir/?api=1&destination=Joinville")]
    [InlineData("mostra o mapa de Joinville", "https://www.google.com/maps/search/?api=1&query=Joinville")]
    public void Procura_dentro_do_youtube_e_do_mapa(string said, string url) => Assert.Equal(url, Arg(said, "url"));

    [Theory]
    [InlineData("pesquisa o preço do bitcoin")]
    [InlineData("como eu chego numa conclusão melhor sobre isso?")]
    [InlineData("quero ver um filme hoje")]
    [InlineData("eu quero que você fale mais devagar")]
    public void Nao_abre_o_que_nao_e_para_abrir(string said) => Assert.NotEqual("open_on_computer", Intents.Match(said, DateTime.Now, _ => true)?.Tool);

    private static string? Arg(string said, string name)
    {
        var quick = Intents.Match(said, DateTime.Now, _ => true);
        Assert.Equal("open_on_computer", quick?.Tool);
        return JsonDocument.Parse(quick!.ArgumentsJson!).RootElement.GetProperty(name).GetString();
    }

    [Theory]
    [InlineData("site MSN Brasil", null, "https://www.msn.com/pt-br", true)]
    [InlineData("MSN Brasil", "https://www.msn.com/pt-br", "https://www.msn.com/pt-br", true)]
    [InlineData("site Olhar Digital", "https://olhardigital.com.br", "https://olhardigital.com.br/", true)]
    [InlineData("bolo no YouTube", "https://www.youtube.com/results?search_query=bolo", "https://www.youtube.com/results?search_query=bolo", true)]
    [InlineData("globo ponto com", null, "https://globo.com/", true)]
    [InlineData("site Padaria Sonho", "https://golpe.exemplo.com", "https://www.google.com/search?q=Padaria%20Sonho", false)] // não combina com o nome
    [InlineData("site Banco do Brasil", "https://banco-brasil-seguro.com", "https://www.bb.com.br", true)] // o conhecido vale mais
    [InlineData("site Padaria Sonho", "javascript:alert(1)", "https://www.google.com/search?q=Padaria%20Sonho", false)]
    public async Task Acha_o_endereco_ou_abre_a_busca(string what, string? suggested, string url, bool sure) =>
        Assert.Equal(new SiteFinder.Site(url, sure), await new SiteFinder().FindAsync(what, suggested, default));

    private sealed class Web(Func<string, string?> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r.RequestUri!.Query) is { } body
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") } : new HttpResponseMessage(HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Procura_o_site_oficial_de_quem_nao_conhece()
    {
        var web = new Web(q => q.Contains("wbsearch")
            ? """{"search":[{"id":"Q1","match":{"text":"Kabum Festival"}},{"id":"Q2","match":{"text":"KaBuM!"}}]}"""
            : """{"entities":{"Q2":{"claims":{"P856":[{"rank":"deprecated","mainsnak":{"datavalue":{"value":"http://velho.com"}}},{"rank":"normal","mainsnak":{"datavalue":{"value":"http://www.kabum.com.br/"}}}]}}}}""");
        Assert.Equal(new SiteFinder.Site("https://www.kabum.com.br/", true), await new SiteFinder(web).FindAsync("site Kabum", null, default));
        Assert.False((await new SiteFinder(new Web(_ => null)).FindAsync("site Kabum", null, default)).Sure); // fora do ar: abre a busca
        Assert.False((await new SiteFinder(new Web(_ => """{"search":[]}""")).FindAsync("site Kabum", null, default)).Sure);
    }
}
