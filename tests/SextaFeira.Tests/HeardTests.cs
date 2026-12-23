using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>O que o celular mostrou: "Gmail" ouvido como "e-mail", e a mesma resposta três vezes.</summary>
public sealed class HeardTests
{
    [Theory] // o que cada ouvido escreveu de verdade
    [InlineData("Você está conectada ao meu Gimeo?", "Você está conectada ao meu Gmail?")]
    [InlineData("Você está conectada com o meu Gimea?", "Você está conectada com o meu Gmail?")]
    [InlineData("Conecta o Gimeil.", "Conecta o Gmail.")]
    [InlineData("Conecta o Gu email", "Conecta o Gmail")]
    [InlineData("Tem mensagem nova no meu e mail?", "Tem mensagem nova no meu e-mail?")]
    [InlineData("Lê os meus últimos emails.", "Lê os meus últimos e-mails.")]
    [InlineData("Abre o Spotiff", "Abre o Spotify")]
    [InlineData("Pesquisa no Google o preço do Ipone.", "Pesquisa no Google o preço do iPhone.")]
    [InlineData("Quem ganhou o jogo do Corintins ontem?", "Quem ganhou o jogo do Corinthians ontem?")]
    [InlineData("curiosidade sobre o Corintinas", "curiosidade sobre o Corinthians")]
    [InlineData("pesquisa o site do Baixa King no Google", "pesquisa o site do Baixaki no Google")]
    [InlineData("Salve essa mudança no github", "Salve essa mudança no GitHub")]
    public void Nome_ouvido_pelo_som_vira_o_nome(string heard, string text) => Assert.Equal(text, HeardNames.Fix(heard));

    [Theory]
    [InlineData("O meu irmão gêmeo mora em Joinville.")]
    [InlineData("Ela gemeu de dor e me ligou.")]
    [InlineData("Põe aí o fone de ouvido.")]
    [InlineData("Lê a carta aos Coríntios.")]
    [InlineData("Gravei um vídeo e a Maria viu.")]
    [InlineData("Que horas são?")]
    public void Palavra_do_portugues_fica_como_esta(string text) => Assert.Equal(text, HeardNames.Fix(text));

    private static string? Phone(string said, params AgentPair[] recent) => Unavailable.Answer(said, null, _ => false, recent);

    [Theory]
    [InlineData("Conecta Gmail.")]
    [InlineData("Você consegue acessar o meu Gmail?")]
    [InlineData("Você está conectada ao meu e-mail?")]
    [InlineData("Lê os meus últimos e-mails.")]
    [InlineData("Me lembra de tomar remédio às oito")]
    [InlineData("Coloca um timer de dez minutos")]
    [InlineData("O que tem na minha agenda amanhã?")]
    [InlineData("Toca uma música do Djavan")]
    [InlineData("Manda um WhatsApp pra minha mãe")]
    public void Sem_a_ferramenta_ela_diz_que_nao_faz(string said) => Assert.Contains("ainda não consigo", Phone(said)!, StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("Me lembra qual é a capital da Austrália?")]
    [InlineData("Qual a diferença entre e-mail e carta?")]
    [InlineData("O e-mail dela é ana@exemplo.com")]
    [InlineData("Você gosta de música?")]
    [InlineData("Coloca leite na lista de compras")]
    [InlineData("Como está o tempo?")]
    public void O_que_nao_e_pedido_disso_segue_normal(string said) => Assert.Null(Phone(said));

    [Fact]
    public void Insistir_muda_a_resposta()
    {
        var said = new List<AgentPair>();
        for (var i = 0; i < 3; i++) said.Add(new("Lê o meu Gmail", Phone("Lê o meu Gmail", [.. said])!));
        Assert.Equal(3, said.Select(p => p.Reply).Distinct().Count());
    }

    [Fact]
    public void No_computador_ensina_a_conectar_e_com_a_ferramenta_nao_se_mete()
    {
        Assert.Contains("conecta Gmail", Unavailable.Answer("Lê os meus e-mails", null, t => t == "connect_service", [])!);
        Assert.Null(Unavailable.Answer("Lê os meus e-mails", null, t => t is "connect_service" or "gmail__", []));
    }

    [Fact]
    public void O_assunto_reconhecido_pelo_sentido_tambem_vale_so_com_certeza()
    {
        Assert.NotNull(Unavailable.Answer("Chegou coisa nova pra mim?", new Route("email", 0.9f, "email", []), _ => false, []));
        Assert.Null(Unavailable.Answer("Chegou coisa nova pra mim?", new Route("email", 0.5f, "email", []), _ => false, []));
    }

    [Fact]
    public void Resposta_pronta_repetida_muda_de_forma()
    {
        const string ready = "Consigo ler os seus e-mails, sim.";
        List<AgentMessage> before = [AgentMessage.User("lê?"), AgentMessage.Assistant(ready)];
        var second = Parrot.Again(ready, "lê?", before)!;
        Assert.StartsWith("Como eu disse: consigo", second);
        before.AddRange([AgentMessage.User("lê?"), AgentMessage.Assistant(second)]);
        Assert.Contains("de outro jeito", Parrot.Again(ready, "lê?", before));
        Assert.Null(Parrot.Again(ready, "não ouvi, repete", before));
        Assert.Null(Parrot.Again("De nada.", "obrigado", [AgentMessage.User("obrigado"), AgentMessage.Assistant("De nada.")]));
    }

    [Fact]
    public async Task Vetores_guardados_nao_sao_calculados_de_novo_e_o_texto_nao_vai_para_o_disco()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vetores-{Guid.NewGuid():N}.bin");
        try
        {
            var asked = 0;
            LocalEmbedder New(string model) => new((texts, _) =>
            {
                asked += texts.Count;
                return Task.FromResult<IReadOnlyList<float[]>>([.. texts.Select(t => new float[] { t.Length, 1, 2 })]);
            }, Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalEmbedder>.Instance, new VectorCache(path, () => model));
            var first = await New("a").EmbedAsync(["frase secreta", "outra frase"]);
            var again = await New("a").EmbedAsync(["outra frase", "frase secreta"]);
            Assert.Equal(2, asked);
            Assert.Equal(first![0], again![1]);
            Assert.DoesNotContain("secreta", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)));
            await New("outro modelo").EmbedAsync(["frase secreta", "outra frase"]);
            Assert.Equal(4, asked);
            File.WriteAllBytes(path, [1, 2, 3]); // cortado no meio: recalcula em vez de quebrar
            Assert.NotNull(await New("a").EmbedAsync(["x", "y"]));
        }
        finally { File.Delete(path); }
    }

    private const string Forecast = "Local: Itajaí, Santa Catarina (cidade que a pessoa informou)\nAgora: 34°C (sensação 42°C), nublado, umidade 61%, vento 9 km/h.\nHoje: nublado, mín 22°C, máx 35°C, chance de chuva 21%.\nAmanhã: pancadas de chuva, mín 21°C, máx 29°C, chance de chuva 80%.\nDepois de amanhã: chuva, mín 20°C, máx 25°C, chance de chuva 45%.\n";

    [Theory]
    [InlineData("Como está o tempo?", "Em Itajaí faz 34 graus agora, com sensação de 42, nublado. Hoje chega a 35, com 21% de chance de chuva.")]
    [InlineData("Vai chover hoje?", "Acho difícil: só 21% de chance de chuva hoje em Itajaí, com máxima de 35 graus.")]
    [InlineData("Vai chover amanhã em Itajaí?", "É bem provável: 80% de chance de chuva amanhã em Itajaí, com máxima de 29 graus.")]
    [InlineData("Como vai estar o tempo depois de amanhã?", "Em Itajaí, depois de amanhã: chuva, entre 20 e 25 graus, com 45% de chance de chuva.")]
    [InlineData("Como vai estar o tempo no sábado?", null)]  // o resultado só tem três dias: quem explica é o modelo
    [InlineData("Vai chover de tarde?", null)]
    public void Tempo_e_respondido_com_os_numeros_da_consulta(string said, string? reply) => Assert.Equal(reply, WeatherTalk.Say(Forecast, said));

    [Fact]
    public void Tempo_com_erro_ou_palpite_de_lugar()
    {
        Assert.Null(WeatherTalk.Say("Não encontrei a cidade 'Xis'.", "Como está o tempo em Xis?"));
        Assert.Contains("me diz qual é", WeatherTalk.Say(Forecast.Replace("cidade que a pessoa informou", "palpite pelo provedor de internet"), "Como está o tempo?"));
        Assert.StartsWith("Onde você está faz 34", WeatherTalk.Say(Forecast.Replace("Itajaí, Santa Catarina (cidade que a pessoa informou)", "onde a pessoa está (localização do aparelho)"), "Como está o tempo?"));
    }

    [Theory]
    [InlineData(true, "- Marina", "Marina")]
    [InlineData(false, "dois:\n- Marina\n- Banco", "dois:\nMarina\nBanco")]
    [InlineData(false, "guarda-chuva - o azul", "guarda-chuva - o azul")]
    [InlineData(true, "-3 graus", "-3 graus")]
    public void Traco_de_lista_nao_e_falado(bool fresh, string text, string clean) => Assert.Equal(clean, SmallTalk.WithoutList(fresh, text));

    [Fact]
    public void Som_vira_faixas_normalizadas()
    {
        var sound = Enumerable.Range(0, 16000).Select(i => (float)Math.Sin(2 * Math.PI * 440 * i / 16000) * (i < 8000 ? 1 : 0.01f)).ToArray();
        var mel = MelSpectrogram.Compute(sound, out var frames);
        Assert.Equal((100, 128 * 100), (frames, mel.Length));
        Assert.All(Enumerable.Range(0, 128), b => Assert.InRange(mel.Skip(b * frames).Take(frames).Average(), -0.01, 0.01));
        Assert.DoesNotContain(mel, float.IsNaN);
        MelSpectrogram.Compute([], out frames); // silêncio nenhum não pode quebrar
        Assert.Equal(2, frames);
    }
}
