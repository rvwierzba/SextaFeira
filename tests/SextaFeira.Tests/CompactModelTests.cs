using Xunit;
using SextaFeira.Application.Agent;

namespace SextaFeira.Tests;

public class CompactModelTests
{
    [Theory]
    [InlineData("lfm3-br:q4", true)]
    [InlineData("gemma4:e2b-voz", false)]
    [InlineData(null, false)]
    public void Perfil_enxuto_so_para_o_modelo_do_celular(string? model, bool compact) => Assert.Equal(compact, ModelProfile.For(model).Compact);

    [Theory]
    [InlineData(new[] { "<conteudo_", "externo>Oi, Ana</conteudo_externo>" }, "Oi, Ana")]
    [InlineData(new[] { "5 < 10", " e 3 > 2" }, "5 < 10 e 3 > 2")]
    [InlineData(new[] { "tudo certo" }, "tudo certo")]
    [InlineData(new[] { "<", "\nLembrete: às nove" }, "\nLembrete: às nove")]
    [InlineData(new[] { "acabou em <" }, "acabou em <")]
    public void Marca_interna_nunca_e_falada_e_o_resto_passa(string[] pieces, string expected)
    {
        var filter = new TagFilter();
        Assert.Equal(expected, string.Concat(pieces.Select(filter.Push)) + filter.Flush());
    }

    [Theory]
    [InlineData("{}", "a previsão do tempo em Curitiba", "Curitiba")]
    [InlineData("""{"city":"Recife"}""", "e o tempo em Recife?", "Recife")]
    [InlineData("{}", "vai chover hoje?", null)]
    public void Cidade_dita_e_esquecida_pelo_modelo_e_completada(string args, string said, string? city)
    {
        var fixedCall = ConversationAgent.WithCity(new("1", "get_weather", args), said);
        Assert.Equal(city, System.Text.Json.JsonDocument.Parse(fixedCall.ArgumentsJson).RootElement.TryGetProperty("city", out var c) ? c.GetString() : null);
    }

    [Theory]
    [InlineData("não, deixa pra lá", true)]
    [InlineData("cancela", true)]
    [InlineData("não, muda o assunto para reunião", false)]
    [InlineData("sim", false)]
    [InlineData("não?", false)]
    public void Recusa_clara_e_respondida_pelo_codigo(string said, bool refused) => Assert.Equal(refused, Approval.IsNo(said));
}
