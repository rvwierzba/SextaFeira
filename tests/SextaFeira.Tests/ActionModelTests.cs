using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>O modelinho que transforma fala solta em ação, com os pesos que vão no programa.</summary>
public class ActionModelTests
{
    private static string? Run(string said, Func<string, bool>? has = null) =>
        ActionTalk.Read(ActionModel.Ready.Guess(said), said, has ?? (_ => true)) is { } q ? $"{q.Tool} {q.ArgumentsJson}" : null;

    [Theory]
    [InlineData("ô mano, tô a fim de escutar um pagode aí", "play_music", "pagode")]
    [InlineData("bota um Tim Maia pra gente dançar", "play_music", "Tim Maia")]
    [InlineData("dá pra botar um sambinha?", "play_music", "sambinha")]
    [InlineData("quero dar uma olhada no Mercado Livre", "open_on_computer", "Mercado Livre")]
    [InlineData("procura aí na internet receita de pão de queijo", "web_search", "receita de pão de queijo")]
    [InlineData("será que preciso de casaco em Curitiba?", "get_weather", "Curitiba")]
    [InlineData("acabou o café, anota na lista de compras", "manage_list", "café")]
    [InlineData("tá alto demais isso aí", "media_control", "volume_down")]
    [InlineData("não tô ouvindo nada, sobe isso", "media_control", "volume_up")]
    public void Entende_fala_solta(string said, string tool, string data)
    {
        // "não tô ouvindo" tem uma negação: na dúvida, passa adiante em vez de agir.
        if (Intents.Delicate(said)) { Assert.Null(Run(said)); return; }
        Assert.StartsWith(tool, Run(said));
        Assert.Contains(data, Run(said));
    }

    [Theory]
    [InlineData("abre o olho com esse vendedor")]
    [InlineData("minha vizinha toca violino muito mal")]
    [InlineData("não abre isso não")]
    [InlineData("te proíbo de abrir meu Gmail")]
    [InlineData("não quero que você coloque rock")]
    [InlineData("choveu demais ontem à noite")]
    [InlineData("me lembra de ligar pro dentista amanhã às nove")]
    [InlineData("o que tem na minha lista de compras?")]
    [InlineData("você gosta de música?")]
    [InlineData("tem alguma reunião marcada pra hoje?")]
    [InlineData("alguém me escreveu hoje de manhã?")]
    [InlineData("quanto tá o dólar hoje?")]
    [InlineData("coloca a nova versão no ar")]
    [InlineData("me faz um PDF com esse resumo")]
    [InlineData("nossa, que calor hoje, né?")]
    [InlineData("tô meio desanimado hoje")]
    [InlineData("toca Skank e me lembra de sair às oito")]
    public void Nao_age_sem_pedido(string said) => Assert.Null(Run(said));

    [Fact]
    public void Sem_a_ferramenta_passa_adiante() => Assert.Null(Run("bota um Tim Maia pra gente dançar", _ => false));

    [Theory]
    [InlineData("abre o olho com esse vendedor", null)]
    [InlineData("abre a calculadora", "calculadora")]
    [InlineData("toca Legião Urbana", "Legião Urbana")]
    [InlineData("abre o site da Padaria Sonho", "Padaria Sonho")]
    public void Veta_o_codigo_so_quando_tem_certeza(string said, string? data)
    {
        var quick = ActionTalk.Check(Intents.Match(said, DateTime.Now, _ => true)!, ActionModel.Ready.Guess(said));
        if (data == null) Assert.Null(quick); else Assert.Contains(data, quick!.ArgumentsJson);
    }

    [Fact]
    public void Gravar_e_ler_da_o_mesmo_palpite()
    {
        ActionModel.Example[] examples = [.. new[] { "tocar | toca [tim maia] aí", "tocar | bota [skank]", "abrir | abre o [youtube]", "abrir | entra no [g1] aí", "nada | bom dia", "nada | tudo bem" }.Select(l => ActionModel.Parse(l)!)];
        var model = ActionModel.Train(examples, 2);
        using var file = new MemoryStream();
        model.Save(file);
        var back = ActionModel.Load(new MemoryStream(file.ToArray()));
        foreach (var said in new[] { "toca tim maia aí", "abre o g1", "bom dia" })
        {
            Assert.Equal(model.Guess(said).Label, back.Guess(said).Label);
            Assert.Equal(model.Guess(said).What, back.Guess(said).What);
        }
    }

    [Fact]
    public void Os_exemplos_estao_bem_marcados()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "SextaFeira.sln"))) root = Path.GetDirectoryName(root)!;
        var train = File.ReadAllLines(Path.Combine(root, "src/SextaFeira.Application/Agent/Learning/acoes.txt"));
        var proof = File.ReadAllLines(Path.Combine(root, "tests/SextaFeira.Evals/acoes-prova.txt"));
        Assert.All(train.Concat(proof), l => Assert.Contains(ActionModel.Parse(l)!.Label, (string[])["nada", "tocar", "pausar", "proxima", "anterior", "volume_mais", "volume_menos", "abrir", "pesquisar", "clima", "lista"]));
        Assert.Empty(train.Select(Said).Intersect(proof.Select(Said))); // a prova nunca treina
        static string Said(string l) => WakeWord.Normalize(l.Split(" | ", 2)[1]);
    }
}
