using SextaFeira.Application.Agent;
using Xunit;

namespace SextaFeira.Tests;

public class SpokenNamesTests
{
    [Theory]
    [InlineData("Abri o GitHub para você.", "Abri o guit râb para você.")]
    [InlineData("O arquivo está no Google Drive.", "O arquivo está no gúgol dráiv.")]
    [InlineData("Chamei o CLAUDE, e o link chegou.", "Chamei o clôd, e o línqui chegou.")]
    [InlineData("O Wi-Fi caiu?", "O uai fai caiu?")]
    public void Foreign_names_reach_the_voice_as_they_sound(string shown, string spoken) => Assert.Equal(spoken, SpokenNames.ForVoice(shown));

    [Theory]
    [InlineData("Toquei no Spotify e mandei no WhatsApp.")] // já saem claros
    [InlineData("A Claudete aprendeu a linkar.")]           // pedaço de palavra não conta
    [InlineData("Lisboa é a capital de Portugal.")]
    public void Everything_else_is_untouched(string text) => Assert.Equal(text, SpokenNames.ForVoice(text));
}
