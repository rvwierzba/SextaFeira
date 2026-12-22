using Xunit;
using SextaFeira.Application.Agent;
using SextaFeira.Infrastructure.Voice;

namespace SextaFeira.Tests;

public class SpokenPiecesTests
{
    [Fact]
    public void Junta_o_audio_dos_dois_pedacos_na_ordem() => Assert.Equal(new byte[] { 1, 2, 3, 4 }, SpokenPieces.Join([1, 2], [3, 4]));

    [Fact]
    public void Sem_o_primeiro_pedaco_ou_longo_demais_nao_junta()
    {
        Assert.Null(SpokenPieces.Join(null, [1, 2]));
        Assert.Null(SpokenPieces.Join(new byte[20 * 32000], new byte[9 * 32000]));
    }

    [Theory]
    [InlineData("Pesquisa o site do Baixaki no Google.", "Pesquisa o site do Baixaki no Google.")]
    [InlineData("Pesquisa.", "Pesquisa o site do Baixa aqui. No Google.")] // a segunda escuta perdeu quase tudo
    [InlineData("", "Pesquisa o site do Baixa aqui. No Google.")]
    public void Fica_com_a_fala_inteira_se_ela_nao_perdeu_palavras(string whole, string expected) =>
        Assert.Equal(expected, SpokenPieces.Best(whole, "Pesquisa o site do Baixa aqui.", "No Google."));

    [Theory]
    [InlineData("Ler os meus últimos e<unk>mails.", "Ler os meus últimos e-mails.")]
    [InlineData("Oi <unk>.", "Oi.")]
    [InlineData("<unk>", "")]
    public void Simbolo_desconhecido_nao_aparece(string heard, string expected) => Assert.Equal(expected, ParakeetSpeechToText.Clean(heard));

    [Fact]
    public void Modelo_de_outro_formato_e_recusado() => Assert.Throws<InvalidDataException>(() => TransducerSplit.Split([0x3A, 0x00]));

    [Fact]
    public void Etiquetas_dizem_que_e_tdt() => Assert.Contains("parakeet-tdt", System.Text.Encoding.UTF8.GetString(TransducerSplit.EncoderTags()));
}
