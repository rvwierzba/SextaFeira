using System.Net;
using System.Text;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Tools;
using SextaFeira.WebApi.Hosting;
using Xunit;

namespace SextaFeira.Tests;

public class LocationTests
{
    private readonly List<string> _asked = [];
    private readonly string _file = Path.Combine(Directory.CreateTempSubdirectory().FullName, "place.json");

    private sealed class Net(List<string> asked) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            asked.Add(url);
            var json = url.Contains("name=Itajay") ? "{}"
                : url.Contains("geocoding") ? """{"results":[{"name":"Itajaí","admin1":"Santa Catarina","latitude":-26.91,"longitude":-48.66}]}"""
                : url.Contains("nominatim") ? """{"address":{"town":"Itajaí","state":"Santa Catarina"}}"""
                : """{"success":true,"city":"Joinville","region":"Santa Catarina","latitude":-26.30,"longitude":-48.85}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Phone(DevicePosition? at) : ILocator
    {
        public bool Asked;
        public Task<DevicePosition?> WhereAsync(string? deviceId, bool ask, CancellationToken ct) { Asked |= ask; return Task.FromResult(at); }
    }

    private static DevicePosition At(double accuracy) => new(-26.9078271, -48.6619934, accuracy, DateTime.UtcNow);
    private static Task<string> RunAsync(PlaceFinder places, string tool, string args = "{}") =>
        places.GetTools().Single(t => t.Spec.Name == tool).InvokeAsync(System.Text.Json.JsonDocument.Parse(args).RootElement, new ToolContext("c", "d"), default);

    [Fact]
    public async Task O_aparelho_vale_mais_e_a_posicao_exata_nao_sai_daqui()
    {
        var place = await new PlaceFinder(new Net(_asked), new Phone(At(30)), _file).FindAsync("d", false, default);
        Assert.Equal(("Itajaí, Santa Catarina", PlaceSource.Device), (place!.Name, place.Source));
        Assert.Contains("lat=-26.91&lon=-48.66&", Assert.Single(_asked));
    }

    [Fact]
    public async Task Localizacao_vaga_do_computador_perde_para_a_cidade_informada()
    {
        var phone = new Phone(At(50_000));
        var places = new PlaceFinder(new Net(_asked), phone, _file);
        Assert.Equal(PlaceSource.Provider, (await places.FindAsync("d", false, default))!.Source);
        Assert.True(phone.Asked); // sem nada melhor, pede a permissão
        Assert.Contains("Itajaí, Santa Catarina", await RunAsync(places, "set_place", """{"city":"Itajay"}"""));
        phone.Asked = false;
        Assert.Equal(("Itajaí, Santa Catarina", PlaceSource.Told), (await places.FindAsync("d", false, default)) is { } p ? (p.Name, p.Source) : default);
        Assert.False(phone.Asked);
    }

    [Fact]
    public async Task Palpite_do_provedor_e_dito_como_palpite() =>
        Assert.StartsWith("Não sei ao certo.", await RunAsync(new PlaceFinder(new Net(_asked), new Phone(null), _file), "where_am_i"));

    [Theory]
    [InlineData("Você está redondamente enganado. Eu estou numa cidade chamada Itajay.", "set_place", "Itajay")]
    [InlineData("eu moro em São José dos Campos", "set_place", "São José dos Campos")]
    [InlineData("moro em um apartamento pequeno", null, null)]
    [InlineData("Onde eu estou?", "where_am_i", null)]
    [InlineData("qual é a minha localização atual?", "where_am_i", null)]
    [InlineData("onde eu estou errando?", null, null)]
    public void Reconhece_a_cidade_e_a_pergunta(string said, string? tool, string? city)
    {
        var quick = Intents.Match(said, DateTime.Now, _ => true);
        Assert.Equal(tool, quick?.Tool);
        if (city != null) Assert.Contains(city, quick!.ArgumentsJson);
    }

    [Theory]
    [InlineData("Но Google.", "No Google.")]
    [InlineData("Você está aí?", "Você está aí?")]
    public void Letra_russa_vira_o_som_que_a_pessoa_disse(string heard, string text) => Assert.Equal(text, SextaFeira.Infrastructure.Voice.ParakeetSpeechToText.InLatin(heard));

    [Fact]
    public void O_aviso_da_pesquisa_nao_repete_a_fala_inteira() =>
        Assert.True(BackgroundTaskWorker.Short("É sobre isso, é sobre isso que eu estou falando. Eu quero que você consiga a localização em tempo real.").Length <= 60);
}
