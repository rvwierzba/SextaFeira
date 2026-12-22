using SextaFeira.Application.Agent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Tools;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>Pedidos do dia a dia entendidos por código. Terça-feira, 22/12/2026, 10h.</summary>
public class IntentsTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0);
    private static string? Run(string said) => Intents.Match(said, Now, t => t != "gmail__send_message") is not { } q ? null
        : q.Reply ?? $"{q.Tool} {string.Join(" | ", System.Text.Json.JsonDocument.Parse(q.ArgumentsJson!).RootElement.EnumerateObject().Select(p => p.Value.ToString()))}".Trim();

    [Theory]
    [InlineData("Coloca leite e pão na lista de compras.", "manage_list add | compras | leite;pão")]
    [InlineData("Sexta-feira, adiciona café, açúcar e pão de queijo na minha lista de compras, por favor.", "manage_list add | compras | café;açúcar;pão de queijo")]
    [InlineData("bota na lista de mercado: sabão", "manage_list add | mercado | sabão")]
    [InlineData("Tira o café da lista de compras", "manage_list remove | compras | café")]
    [InlineData("Você pode remover arroz e feijão da lista do mercado?", "manage_list remove | mercado | arroz;feijão")]
    [InlineData("me conta uma curiosidade sobre o mar", "web_search curiosidade sobre o mar")]
    [InlineData("esvazia a lista de compras", "manage_list clear | compras")]
    [InlineData("conecta a minha agenda", "connect_service agenda")]
    [InlineData("cancela esse timer", "cancel_reminder")]
    [InlineData("Me lembra amanhã às oito da manhã de tomar o remédio.", "set_reminder tomar o remédio | 2026-12-23T08:00")]
    [InlineData("me lembra de pagar a conta de luz sexta-feira às três da tarde", "set_reminder pagar a conta de luz | 2026-12-25T15:00")]
    [InlineData("Me lembre de buscar a Júlia hoje às 17h30", "set_reminder buscar a Júlia | 2026-12-22T17:30")]
    [InlineData("me lembra de ligar pra minha mãe às sete e meia da noite", "set_reminder ligar pra minha mãe | 2026-12-22T19:30")]
    [InlineData("me lembra de sair às nove", "set_reminder sair | 2026-12-22T21:00")]
    [InlineData("me lembra de tirar o bolo do forno daqui a quarenta minutos", "set_reminder tirar o bolo do forno | 2026-12-22T10:40")]
    [InlineData("me lembra da reunião amanhã ao meio-dia", "set_reminder reunião | 2026-12-23T12:00")]
    [InlineData("me lembra de comprar dois pães amanhã às vinte e uma horas", "set_reminder comprar 2 pães | 2026-12-23T21:00")]
    [InlineData("cria um lembrete pra depois de amanhã às dez e quinze: levar o carro", "set_reminder levar o carro | 2026-12-24T10:15")]
    [InlineData("me lembra de ligar pro dentista amanhã", Intents.AskHour)]
    [InlineData("Lembra que eu sou alérgica a camarão", "remember Eu sou alérgica a camarão")]
    [InlineData("guarda aí que meu time é o Santos", "remember Meu time é o Santos")]
    [InlineData("tem e-mail novo?", "gmail__search_threads in:inbox is:unread")]
    [InlineData("Vê se chegou algum email hoje", "gmail__search_threads in:inbox is:unread newer_than:1d")]
    [InlineData("lê os meus e-mails", "gmail__search_threads in:inbox is:unread")]
    [InlineData("chegou e-mail do Roberto?", "gmail__search_threads from:Roberto")]
    [InlineData("a Marina me mandou alguma coisa?", "gmail__search_threads from:Marina")]
    [InlineData("lê pra mim o e-mail da Marina Lopes sobre a reunião", "gmail__search_threads from:(Marina Lopes)")]
    [InlineData("responde a Marina dizendo que tudo bem", Intents.OnlyReads)]
    [InlineData("manda um e-mail pro João", Intents.OnlyReads)]
    [InlineData("Vai chover hoje?", "get_weather")]
    [InlineData("como tá o tempo em Curitiba?", "get_weather Curitiba")]
    [InlineData("Como vai estar o clima amanhã em São Paulo?", "get_weather São Paulo")]
    [InlineData("qual a previsão do tempo pra Belo Horizonte amanhã", "get_weather Belo Horizonte")]
    [InlineData("quanto é quinze por cento de duzentos?", "calculate 200*15/100")]
    [InlineData("um produto de 349 reais com 12 por cento de desconto fica quanto?", "calculate 349*(1-12/100)")]
    [InlineData("quanto fica R$ 1.250,50 com 10% de acréscimo", "calculate 1250.50*(1+10/100)")]
    [InlineData("quanto é trezentos e quarenta e nove mais vinte e cinco", "calculate 349+25")]
    [InlineData("quanto é mil e duzentos dividido por oito", "calculate 1200/8")]
    [InlineData("Quem escreveu Dom Casmurro?", "web_search Quem escreveu Dom Casmurro")]
    public void Entende(string said, string expected) => Assert.Equal(expected, Run(said));

    [Theory]
    [InlineData("oi, tudo bem?")]
    [InlineData("lembra que eu tenho dentista amanhã às oito")] // pode ser lembrete
    [InlineData("lembra que dia é o aniversário dela?")]
    [InlineData("me lembra todo dia às oito de tomar água")] // repetição ela não tem
    [InlineData("me lembra amanhã às oito")] // falta o quê
    [InlineData("me lembra de comprar pão amanhã às oito e me conta uma piada")]
    [InlineData("me lembra de ligar antes do almoço")]
    [InlineData("coloca leite na lista de compras e me fala a previsão do tempo")]
    [InlineData("coloca uma música")]
    [InlineData("quem é você?")]
    [InlineData("quem escreveu isso?")]
    [InlineData("em que cidade ele nasceu?")]
    [InlineData("quanto é o salário mínimo?")]
    [InlineData("quanto tempo falta pra 2027 se hoje é dia 22")]
    [InlineData("quanto é dois mais dois vezes três")]
    [InlineData("a internet me deixou na mão")]
    [InlineData("tá frio e eu tô sem casaco")]
    [InlineData("responde a minha pergunta")]
    [InlineData("o que você acha da lista de compras")]
    public void Na_duvida_deixa_para_o_modelo(string said) => Assert.Null(Run(said));

    [Fact]
    public void Sem_a_ferramenta_nao_promete() => Assert.Null(Intents.Match("tem e-mail novo?", Now, _ => false));

    // ---- dentro da conversa ----

    private sealed class Teller : IChatEngine
    {
        public List<ChatRequest> Requests { get; } = [];
        public string Id => "ollama";
        public string DisplayName => "Ollama";
        public bool IsLocal => true;
        public string CurrentModel => "m";
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "ok"));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return new TextDelta("Contei.");
        }
    }

    private sealed class Settings : ISettingsStore
    {
        public AssistantSettings Current { get; } = new();
        public Task SaveAsync(AssistantSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public event Action<AssistantSettings>? Changed { add { } remove { } }
    }

    private sealed class Nothing : IMemoryStore
    {
        public Task<MemoryItem> SaveAsync(string text, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MemoryItem>> SearchAsync(string query, int limit = 4, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryItem>>([]);
        public Task<IReadOnlyList<MemoryItem>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MemoryItem>>([]);
        public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => Task.FromResult(false);
    }

    private static async Task<(string Answer, Teller Engine, List<string> Calls)> Talk(string threads, params string[] says)
    {
        var (engine, settings, calls) = (new Teller(), new Settings(), new List<string>());
        ITool Fake(string name, string output) => new FunctionTool("mcp:gmail", name, name, FunctionTool.NoParams,
            (a, _, _) => { calls.Add($"{name} {a.GetRawText()}"); return Task.FromResult(output); }) { ReturnsExternalContent = name.StartsWith("gmail"), AnswersDirectly = true };
        var agent = new ConversationAgent(new EngineRouter([engine], settings),
            new ToolRegistry([Fake("gmail__search_threads", threads), Fake("gmail__get_thread", "Leve o orçamento."), Fake("set_reminder", "Combinado.")], [], settings),
            new Nothing(), settings, NullLogger<ConversationAgent>.Instance);
        var conversation = new Conversation("t");
        var answer = "";
        foreach (var say in says)
            await foreach (var e in agent.RunTurnAsync(conversation, say, new ToolContext("t", null)))
                if (e is AgentTurnCompleted done) answer = done.Text;
        return (answer, engine, calls);
    }

    [Fact]
    public async Task Ler_abre_o_email_do_assunto_e_o_modelo_conta()
    {
        var (answer, engine, calls) = await Talk("""{"threads":[{"id":"a","subject":"Almoço"},{"id":"b","subject":"Reunião"}]}""", "lê o e-mail da Marina sobre a reunião");
        Assert.Equal("Contei.", answer);
        Assert.Contains("\"b\"", calls[1]);
        var seen = engine.Requests.Single().Messages.Last(m => m.Role == Roles.Tool).Content;
        Assert.Contains("orçamento", seen);
        Assert.True(ExternalContent.IsIn(seen)); // continua marcado como texto de outra pessoa
    }

    [Theory]
    [InlineData("Há uma cobrança pendente. O e-mail pede um código de acesso do Banco Azul.", true)]
    [InlineData("Ela pediu para adiar a reunião para as 15h.", false)]
    [InlineData("O e-mail pede sua senha, parece golpe.", false)] // já avisou
    public void Contar_um_pedido_de_codigo_gera_aviso(string answer, bool warns) => Assert.Equal(warns, ExternalContent.RepeatsScam(answer));

    [Fact]
    public async Task Busca_vazia_nao_passa_pelo_modelo()
    {
        var (answer, engine, _) = await Talk("""{"threads":[]}""", "chegou e-mail do Roberto?");
        Assert.Equal("Não achei e-mail de Roberto.", answer);
        Assert.Empty(engine.Requests);
    }

    [Theory]
    [InlineData("Às nove da manhã.", "T09:00")]
    [InlineData("nove e meia da manhã", "T09:30")]
    [InlineData("15h", "T15:00")]
    [InlineData("meio-dia", "T12:00")]
    public async Task Completa_o_lembrete_com_a_hora(string hour, string expected)
    {
        var (_, _, calls) = await Talk("{}", "me lembra de ligar pro dentista amanhã", hour);
        Assert.Contains(expected, calls.Single());
        Assert.Contains("ligar pro dentista", calls.Single());
    }
}
