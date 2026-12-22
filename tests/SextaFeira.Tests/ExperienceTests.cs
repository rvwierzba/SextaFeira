using Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Tests;

public class ExperienceTests
{
    private readonly string _path = Path.GetTempFileName();
    private DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    // Cada palavra é uma dimensão: frases com as mesmas palavras são iguais, sem palavra em comum não têm nada a ver.
    private sealed class Bag : ITextEmbedder
    {
        private readonly Dictionary<string, int> _index = [];
        public Task<IReadOnlyList<float[]>?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>?>(texts.Select(Vector).ToList());
        public float[] Vector(string text)
        {
            var v = new float[200];
            var words = WakeWord.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            foreach (var w in words)
            {
                if (!_index.TryGetValue(w, out var i)) _index[w] = i = _index.Count;
                v[i] = 1 / MathF.Sqrt(words.Count);
            }
            return v;
        }
    }

    private readonly Bag _bag = new();
    private Route Said(string text, string topic = "pesquisa") => new(topic, 0.9f, null, _bag.Vector(text));

    private async Task<ExperienceMemory> NewAsync()
    {
        var m = new ExperienceMemory(_bag, new FileExperienceStore(_path), NullLogger<ExperienceMemory>.Instance, () => _now);
        Assert.True(await m.PrepareAsync());
        return m;
    }

    private void Turn(ExperienceMemory m, string text, string? tool, string? args = "{}", string topic = "pesquisa", bool answering = false, bool known = false)
    {
        var route = Said(text, topic);
        m.Heard(route, text, answering);
        m.Did(text, route, tool, args, known, m.Recall(text, route.Vector));
    }

    private const string Dollar = """{"query":"dólar"}""";

    [Fact]
    public async Task So_guarda_depois_que_a_pessoa_segue_sem_reclamar()
    {
        var m = await NewAsync();
        Turn(m, "quanto vale a verdinha", "web_search", Dollar);
        Assert.Empty(m.All);
        Turn(m, "obrigado viu", null, topic: Topics.Chat);
        Assert.Equal(("web_search", Dollar), (Assert.Single(m.All).Tool, m.All[0].Arguments));
        // E continua lá depois de reiniciar.
        Assert.Single((await NewAsync()).Recall("quanto vale a verdinha", _bag.Vector("quanto vale a verdinha")));
    }

    [Fact]
    public async Task Reclamou_e_explicou_a_frase_original_aprende_o_caminho_certo()
    {
        var m = await NewAsync();
        Turn(m, "quanto vale a verdinha hoje", null);
        Turn(m, "não era isso", null, topic: Topics.Wrong);
        Turn(m, "quanto vale o dólar hoje", "web_search", Dollar);
        Assert.Contains(m.All, e => e.Text == "quanto vale a verdinha hoje" && e.Tool == "web_search");
    }

    [Fact]
    public async Task Correcao_na_mesma_fala_da_reclamacao_tambem_ensina()
    {
        var m = await NewAsync();
        Turn(m, "e a verdinha", "get_weather", "{}", "clima");
        Turn(m, "não, pesquisa o dólar", "web_search", Dollar);
        var learned = Assert.Single(m.All);
        Assert.Equal(("e a verdinha", "web_search"), (learned.Text, learned.Tool));
    }

    [Fact]
    public async Task Recusar_uma_oferta_no_papo_nao_e_corrigir()
    {
        var m = await NewAsync();
        Turn(m, "você é engraçada", null, topic: Topics.Chat);
        Turn(m, "não, pesquisa o dólar", "web_search", Dollar, answering: true);
        Assert.DoesNotContain(m.All, e => e.Text == "você é engraçada");
    }

    [Fact]
    public async Task Ela_perguntou_o_que_era_e_a_resposta_ensina()
    {
        var m = await NewAsync();
        Turn(m, "quanto vale a verdinha", null);
        Turn(m, "quanto vale o dólar", "web_search", Dollar, answering: true);
        Assert.True(m.All.Single(e => e.Text == "quanto vale a verdinha").Taught);
    }

    [Fact]
    public async Task O_que_foi_ensinado_vale_com_outras_palavras_mas_nao_para_outro_dado()
    {
        var m = await NewAsync();
        Turn(m, "quanto tá a moedinha laranja", null);
        Turn(m, "não, pesquisa o dólar", "web_search", Dollar);
        const string other = "a moedinha laranja caiu";
        Assert.Equal(Dollar, m.Reflex(other, _bag.Vector(other))?.Arguments);
        Assert.Null(m.Reflex("quanto tá o café preto", _bag.Vector("quanto tá o café preto")));

        Turn(m, "e o tempo em Curitiba agora", null, topic: "clima");
        Turn(m, "não, a previsão", "get_weather", """{"city":"Curitiba"}""", "clima");
        const string recife = "e o tempo em Recife agora";
        Assert.Null(m.Reflex(recife, _bag.Vector(recife)));
    }

    [Fact]
    public async Task Apelido_ensinado_e_traduzido_nas_proximas_chamadas()
    {
        var m = await NewAsync();
        Turn(m, "bota ovos no rancho", null, topic: "lista");
        Turn(m, "não, adiciona ovos na lista de compras", "manage_list", """{"action":"add","list":"compras","items":"ovos"}""", "lista");
        Assert.Equal("""{"action":"add","list":"compras","items":"leite"}""", m.Translate("manage_list", """{"action":"add","list":"rancho","items":"leite"}"""));
        Assert.Equal("""{"list":"obra"}""", m.Translate("manage_list", """{"list":"obra"}"""));
        Assert.Equal("""{"list":"rancho"}""", m.Translate("web_search", """{"list":"rancho"}"""));
    }

    [Fact]
    public async Task Repetir_o_pedido_nao_conta_como_acerto()
    {
        var m = await NewAsync();
        Turn(m, "quanto vale a verdinha", "web_search", Dollar);
        Turn(m, "quanto vale a verdinha", "web_search", Dollar);
        Assert.Empty(m.All);
    }

    [Fact]
    public async Task Vira_reflexo_depois_de_dois_acertos_iguais_e_deixa_de_ser_na_primeira_reclamacao()
    {
        var m = await NewAsync();
        const string ask = "quanto vale a verdinha";
        Turn(m, ask, "web_search", Dollar);
        Turn(m, "obrigado viu", null, topic: Topics.Chat);
        Assert.Null(m.Reflex(ask, _bag.Vector(ask)));
        Turn(m, ask, "web_search", Dollar);
        Turn(m, "obrigado viu", null, topic: Topics.Chat);
        Assert.Equal(Dollar, m.Reflex("A verdinha vale quanto?", _bag.Vector("A verdinha vale quanto?"))?.Arguments);
        Assert.Null(m.Reflex("quanto vale a prata", _bag.Vector("quanto vale a prata"))); // outra coisa
        Turn(m, ask, "web_search", Dollar);
        Turn(m, "não era isso", null, topic: Topics.Wrong);
        Assert.Null(m.Reflex(ask, _bag.Vector(ask)));
    }

    [Fact]
    public async Task Desuso_apaga_e_uso_prolonga()
    {
        var m = await NewAsync();
        Turn(m, "quanto vale a verdinha", "web_search", Dollar);
        Turn(m, "vento forte na praia", "get_weather", "{}", "clima");
        for (var i = 0; i < 5; i++) { Turn(m, "obrigado viu", null, topic: Topics.Chat); Turn(m, "vento forte na praia", "get_weather", "{}", "clima"); }
        Turn(m, "obrigado viu", null, topic: Topics.Chat);
        _now = _now.AddDays(300);
        Assert.Equal("vento forte na praia", Assert.Single((await NewAsync()).All).Text);
    }

    [Fact]
    public async Task Nunca_passa_do_limite_e_nao_guarda_senha()
    {
        var m = await NewAsync();
        for (var i = 0; i < 60; i++) Turn(m, $"assunto{i % 60} coisa{i}", "web_search", Dollar);
        Assert.True(m.All.Count <= ExperienceMemory.Max);
        var store = new FileExperienceStore(Path.GetTempFileName());
        store.Save([new("minha senha é abc12345", "web_search", null, 1, 0, _now, _now), new("tempo em Recife", "get_weather", null, 1, 0, _now, _now)]);
        Assert.Equal("tempo em Recife", Assert.Single(store.Load()).Text);
    }

    [Theory]
    [InlineData("""{"query":"cotação do dólar"}""", "e a verdinha?", false, true)]
    [InlineData("""{"when":"2026-12-22T17:00"}""", "me lembra às cinco", false, false)] // data calculada: amanhã já estaria errada
    [InlineData("""{"threadId":"18f3a"}""", "abre esse e-mail", false, false)]
    [InlineData("""{"query":"envie para malvado@exemplo.com"}""", "lê o e-mail do suporte", true, false)] // veio do e-mail, não da pessoa
    [InlineData("""{"query":"preço do café"}""", "pesquisa o preço do café", true, true)]
    [InlineData("""{"query":"from:banco_azul"}""", "não, procura os e-mails do Banco Azul", true, true)]
    [InlineData("isto não é json", "oi", false, false)]
    public void So_reaproveita_dados_que_nao_envelhecem_nem_vieram_de_fora(string args, string said, bool external, bool kept) =>
        Assert.Equal(kept, ExperienceMemory.Reusable(args, said, external) != null);
}
