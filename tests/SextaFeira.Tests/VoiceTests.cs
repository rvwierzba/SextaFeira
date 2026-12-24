using System.Runtime.CompilerServices;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

public class VoiceTests
{
    // Decisão do usuário: só a Erinome fala. Voz reserva já trouxe sotaque de Portugal mais de uma vez.
    [Fact]
    public void A_voz_e_a_Erinome_ate_a_pessoa_escolher_outra()
    {
        var voices = typeof(ErinomeVoice).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(ITextToSpeech)));
        Assert.Equal([typeof(ErinomeVoice), typeof(ChosenVoice)], voices.OrderBy(v => v == typeof(ChosenVoice)));
        Assert.False(new VoiceSettings().GoogleVoice);
    }

    [Fact]
    public async Task Voz_escolhida_que_falha_cai_na_Erinome()
    {
        async Task<List<byte[]>> Say(ISystemVoice? chosen) => await new ChosenVoice(new Fixed([7]), () => chosen).Speak("Oi.").ReadAllAsync().ToListAsync();
        var wav = Pcm.ToWav([1, 0, 2, 0], 24000);
        Assert.Equal([7], Assert.Single(await Say(null)));
        Assert.Equal([7], Assert.Single(await Say(new Phone(() => null))));
        Assert.Equal([7], Assert.Single(await Say(new Phone(() => throw new InvalidOperationException()))));
        Assert.Equal(wav, Assert.Single(await Say(new Phone(() => wav))));
    }

    [Fact]
    public void Som_do_aparelho_chega_a_tela_com_o_cabecalho_que_ela_espera()
    {
        var plain = Pcm.ToWav([1, 0, 2, 0], 22050);
        byte[] extra = [.. plain[..36], .. "LIST"u8, 4, 0, 0, 0, 9, 9, 9, 9, .. plain[36..]];
        Assert.Equal(plain, Pcm.PlainWav(extra));
        Assert.Null(Pcm.PlainWav([1, 2, 3]));
        Assert.Null(Pcm.PlainWav(new byte[100]));
    }

    private sealed class Phone(Func<byte[]?> says) : ISystemVoice
    {
        public Task<byte[]?> SpeakAsync(string text, string language, CancellationToken ct) => Task.FromResult(says());
        public bool OpenInstaller() => false;
    }

    private sealed class Fixed(byte[] sound) : ITextToSpeech
    {
        public string Status => "";
        public System.Threading.Channels.ChannelReader<byte[]> Speak(string text, CancellationToken ct = default, string language = "pt")
        {
            var c = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
            c.Writer.TryWrite(sound); c.Writer.Complete();
            return c.Reader;
        }
    }

    [Fact]
    public void A_tela_so_usa_a_voz_do_navegador_se_a_pessoa_escolher()
    {
        var web = Path.Combine(Root(), "src", "SextaFeira.Web", "src");
        var guilty = Directory.EnumerateFiles(web, "*.ts*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains("speechSynthesis", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("googleVoice.ts", Path.GetFileName(Assert.Single(guilty)));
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
