using System.Runtime.CompilerServices;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

public class VoiceTests
{
    // Decisão do usuário: só a Erinome fala. Voz reserva já trouxe sotaque de Portugal mais de uma vez.
    [Fact]
    public void So_existe_uma_voz()
    {
        var voices = typeof(ErinomeVoice).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(ITextToSpeech)));
        Assert.Equal([typeof(ErinomeVoice)], voices);
    }

    [Fact]
    public void A_tela_nunca_usa_a_voz_do_navegador()
    {
        var web = Path.Combine(Root(), "src", "SextaFeira.Web", "src");
        var guilty = Directory.EnumerateFiles(web, "*.ts*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains("speechSynthesis", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(guilty);
    }

    [Theory]
    [InlineData("oi,  tudo bem", "Oi, tudo bem.")]
    [InlineData("\"Certo\" –", "Certo.")]
    [InlineData("E você, tá bem?", "E você, tá bem?")]
    public void Frase_vai_completa_para_a_voz(string text, string expected) => Assert.Equal(expected, PocketTts.Prepare(text));

    [Fact]
    public void Tokenizador_escolhe_o_melhor_caminho_e_usa_bytes_no_que_nao_conhece()
    {
        var t = new PocketTokenizer("""{"model":{"vocab":[["<unk>",0],["▁",-3],["o",-3],["i",-3],["▁oi",-1],["▁o",-2],["<0xE2>",0],["<0x82>",0],["<0xAC>",0]]}}""");
        Assert.Equal([4], t.Encode("oi"));
        Assert.Equal([4, 1, 6, 7, 8], t.Encode("oi €"));
    }

    private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
