using System.Text.Json;

namespace SextaFeira.Domain.Agent;

// ─────────────────────────────────────────────────────────────────────────────
// Mensagens de conversa (formato neutro, convertido por cada engine)
// ─────────────────────────────────────────────────────────────────────────────

public static class Roles
{
    public const string System = "system";
    public const string User = "user";
    public const string Assistant = "assistant";
    public const string Tool = "tool";
}

/// <param name="ExtraJson">Metadados opacos do provedor que precisam voltar junto da chamada (ex.: thought_signature do Gemini 3).</param>
public sealed record ToolCall(string Id, string Name, string ArgumentsJson, string? ExtraJson = null);

public sealed record AgentMessage(
    string Role,
    string Content,
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? ToolName = null)
{
    /// <summary>
    /// Estado opaco específico da engine que gerou a mensagem (ex.: blocos de raciocínio assinados do Claude,
    /// que precisam voltar intactos no próximo pedido). Outras engines ignoram.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public object? EngineState { get; init; }
    public string? EngineId { get; init; }

    /// <summary>
    /// Contexto do momento da fala (hora, memórias). Fica junto dela até o fim da conversa: mudar o que já foi
    /// enviado faria o modelo local reler o histórico.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Note { get; init; }

    /// <summary>Numa fala da pessoa: a resposta veio de quem viu e-mail, agenda ou outro serviço, e não pode ir para o Gemma do Google.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Private { get; init; }

    public static AgentMessage User(string text) => new(Roles.User, text);
    public static AgentMessage Assistant(string text, IReadOnlyList<ToolCall>? calls = null) => new(Roles.Assistant, text, calls);
    public static AgentMessage ToolResult(ToolCall call, string output) => new(Roles.Tool, output, null, call.Id, call.Name);
}

/// <summary>Definição de ferramenta exposta ao modelo (JSON Schema dos parâmetros).</summary>
public sealed record ToolSpec(string Name, string Description, JsonElement ParametersSchema);

public sealed record ChatRequest(
    string SystemPrompt,
    IReadOnlyList<AgentMessage> Messages,
    IReadOnlyList<ToolSpec> Tools,
    double Temperature = 0.6,
    int MaxTokens = 1024,
    /// <summary>Papo solto: o modelo local varia mais e evita repetir palavras.</summary>
    bool Casual = false);

// ─────────────────────────────────────────────────────────────────────────────
// Eventos de streaming emitidos por uma engine
// ─────────────────────────────────────────────────────────────────────────────

public abstract record ChatEvent;
public sealed record TextDelta(string Text) : ChatEvent;
public sealed record ToolCallsRequested(IReadOnlyList<ToolCall> Calls) : ChatEvent;
/// <summary>Estado opaco que a engine quer anexar à mensagem do assistente desta rodada.</summary>
public sealed record EngineStateCaptured(string EngineId, object State) : ChatEvent;
public sealed record ChatCompleted(int PromptTokens, int CompletionTokens, string? Model = null) : ChatEvent;

/// <summary>
/// Um backend de inferência (Ollama local, OpenAI, Anthropic, Gemini, qualquer API compatível com OpenAI).
/// </summary>
public interface IChatEngine
{
    /// <summary>Identificador estável: "ollama", "groq", "gemini", "openai", "anthropic".</summary>
    string Id { get; }
    string DisplayName { get; }
    bool IsLocal { get; }
    string CurrentModel { get; }
    /// <summary>O serviço pode usar o que recebe para melhorar os produtos dele, com pessoas lendo. O que veio de um serviço conectado não vai para lá.</summary>
    bool MayStudyContent => false;
    /// <summary>Tem o necessário para tentar (ex.: chave preenchida). Não garante que o serviço responda.</summary>
    bool IsConfigured => true;

    /// <summary>Verifica se a engine está pronta (serviço no ar / chave configurada).</summary>
    Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default);

    /// <summary>Modelos de conversa que dá para escolher. Vazio se não deu para consultar.</summary>
    async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) => (await CheckHealthAsync(ct)).Models ?? [];

    /// <summary>Modelos que a chave não pode usar agora, com o motivo (sem cota, sem acesso).</summary>
    IReadOnlyDictionary<string, string> UnavailableModels => new Dictionary<string, string>();

    /// <summary>Faz um pedido mínimo a esse modelo. Devolve o motivo se falhar, ou nulo se respondeu.</summary>
    /// <param name="candidateKey">Chave a experimentar antes de guardar. Nula: a que está guardada.</param>
    Task<string?> TryModelAsync(string model, CancellationToken ct = default, string? candidateKey = null) => Task.FromResult<string?>(null);

    /// <summary>
    /// Deixa lido o começo fixo do pedido (instruções e ferramentas) do jeito mais rápido que o motor tiver, como guardá-lo
    /// no disco. Falso: o motor não faz isso, e quem chama manda o pedido inteiro.
    /// </summary>
    Task<bool> AnchorAsync(ChatRequest request, CancellationToken ct = default) => Task.FromResult(false);

    /// <summary>O modelo está na memória, pronto para responder. Serviços na nuvem estão sempre.</summary>
    Task<bool> IsLoadedAsync(CancellationToken ct = default) => Task.FromResult(true);

    IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, CancellationToken ct = default);
}

/// <summary>O que uma falha de modelo conta, em <see cref="Exception.Data"/>.</summary>
public static class ChatFailure
{
    /// <summary>Um <see cref="TimeSpan"/>: em quanto tempo o serviço volta a aceitar pedidos.</summary>
    public const string RetryAfter = "espera";
}

public sealed record EngineHealth(bool Available, string Detail, IReadOnlyList<string>? Models = null);

// ─────────────────────────────────────────────────────────────────────────────
// Ferramentas
// ─────────────────────────────────────────────────────────────────────────────

/// <param name="UserText">O que a pessoa acabou de dizer: deixa a ferramenta conferir se o modelo inventou um dado.</param>
/// <param name="CompanionKey">Chave do ajudante guardada neste aparelho. Sem ela, ele não pede mudanças no código.</param>
public sealed record ToolContext(string ConversationId, string? DeviceId, string UserText = "", string? CompanionKey = null)
{
    /// <summary>Abre uma página na tela de quem pediu (endereço, título).</summary>
    public Action<string, string>? Show { get; init; }
}

/// <summary>Quando uma ferramenta inofensiva passa a exigir o "sim".</summary>
public enum Caution
{
    None,
    /// <summary>Depois de ler um serviço conectado: um endereço pode levar para fora o que estava num e-mail.</summary>
    AfterPrivateContent,
    /// <summary>Depois de ler qualquer texto de fora: ele pode querer se gravar na memória.</summary>
    AfterExternalContent,
}

public interface ITool
{
    ToolSpec Spec { get; }
    /// <summary>Origem da ferramenta (ex.: "builtin", "code", "mcp:spotify").</summary>
    string Source { get; }
    /// <summary>Inícios de palavra que trazem a ferramenta para a conversa. Vazio = sempre oferecida.</summary>
    IReadOnlyList<string> Topics => [];
    /// <summary>Não nulo quando a ação é sensível (enviar, publicar, apagar): só roda depois do "sim" da pessoa.</summary>
    ApprovalRequest? RequiresApproval(JsonElement arguments) => null;
    /// <summary>Por que este pedido não pode ser atendido, antes de perguntar qualquer coisa. Nulo se pode.</summary>
    string? Refuse(JsonElement arguments, ToolContext context) => null;
    Caution Caution => Caution.None;
    /// <summary>Só o código a chama, a partir do que a pessoa disse. O modelo nem sabe que existe.</summary>
    bool Hidden => false;
    /// <summary>Escondida só dos modelos pequenos. O da nuvem acerta os dados, e sem saber dela dizia que não conseguia abrir um site.</summary>
    bool ForCapable => false;
    /// <summary>Só consulta ou calcula: não guarda nada nem manda nada para fora.</summary>
    bool Harmless => false;
    /// <summary>O resultado já é uma frase pronta para falar.</summary>
    bool AnswersDirectly => false;
    /// <summary>Devolve texto escrito por terceiros, que pode conter ordens maliciosas.</summary>
    bool ReturnsExternalContent => Source.StartsWith("mcp:", StringComparison.Ordinal);
    Task<string> InvokeAsync(JsonElement arguments, ToolContext context, CancellationToken ct);
}

public sealed record ApprovalDetail(string Label, string Value);
/// <param name="Action">O que será feito, no infinitivo: "apagar a lista compras".</param>
public sealed record ApprovalRequest(string Action, IReadOnlyList<ApprovalDetail> Details)
{
    /// <summary>Em vez de "posso?", pergunta qual destas. Escolher já é autorizar.</summary>
    public Choice? Choice { get; init; }
}

/// <param name="Question">A pergunta inteira, para falar.</param>
/// <param name="Argument">Onde a resposta entra nos dados da ferramenta.</param>
public sealed record Choice(string Question, string Argument, IReadOnlyList<ChoiceOption> Options);
/// <param name="Heard">Começos de palavra, sem acento, que valem como esta opção (inclui o que o reconhecimento de voz costuma escrever).</param>
public sealed record ChoiceOption(string Value, string Label, IReadOnlyList<string> Heard);

/// <summary>Fonte dinâmica de ferramentas (ex.: servidores MCP conectados).</summary>
public interface IToolProvider
{
    IReadOnlyList<ITool> GetTools();
}

// ─────────────────────────────────────────────────────────────────────────────
// Memória de longo prazo
// ─────────────────────────────────────────────────────────────────────────────

public sealed record MemoryItem(string Id, string Text, DateTime CreatedAt, double Score = 0);

public interface IMemoryStore
{
    Task<MemoryItem> SaveAsync(string text, CancellationToken ct = default);
    Task<IReadOnlyList<MemoryItem>> SearchAsync(string query, int limit = 4, CancellationToken ct = default);
    Task<IReadOnlyList<MemoryItem>> ListAsync(CancellationToken ct = default);
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
}

// ─────────────────────────────────────────────────────────────────────────────
// Aprendizado com o uso
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Transforma frases em vetores de tamanho 1: frases de sentido parecido ficam próximas.</summary>
public interface ITextEmbedder
{
    /// <summary>Um vetor por frase, na ordem. Nulo se o modelo não está disponível.</summary>
    Task<IReadOnlyList<float[]>?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
}

public sealed record LearnedExample(string Text, string Topic, float Weight, DateTime AtUtc);

public interface ILearningStore
{
    IReadOnlyList<LearnedExample> Load();
    void Save(IReadOnlyList<LearnedExample> examples);
}

/// <summary>Um caminho que ela já usou para atender um pedido, e como se saiu.</summary>
/// <param name="Arguments">Nulo quando só a ferramenta vale para outra vez.</param>
/// <param name="Taught">Veio de uma correção da pessoa, e não de um palpite que deu certo.</param>
public sealed record Experience(string Text, string Tool, string? Arguments, int Wins, int Losses, DateTime AtUtc, DateTime UsedUtc, bool Taught = false);

public interface IExperienceStore
{
    IReadOnlyList<Experience> Load();
    void Save(IReadOnlyList<Experience> experiences);
}

/// <summary>Uma orientação da pessoa sobre como responder. Sem assunto, vale sempre.</summary>
public sealed record Lesson(string Id, string Text, string Topic, DateTime AtUtc);
/// <summary>Algo que ela não pode fazer, conferido pelo código antes de cada ação.</summary>
/// <param name="Tools">Começo do nome das ferramentas proibidas. Vazio = qualquer uma que toque em <paramref name="Target"/>.</param>
/// <param name="Target">Pasta, arquivo ou site proibido.</param>
public sealed record Ban(string Id, string Text, IReadOnlyList<string> Tools, string? Target);

public interface IHouseRules
{
    IReadOnlyList<Lesson> Lessons { get; }
    IReadOnlyList<Ban> Bans { get; }
    void Add(Lesson lesson);
    void Add(Ban ban);
    bool Remove(string id);
}

// ─────────────────────────────────────────────────────────────────────────────
// Voz
// ─────────────────────────────────────────────────────────────────────────────

public sealed record TranscriptionResult(string Text, double NoSpeechProbability, TimeSpan Elapsed);

public interface ISpeechToText
{
    bool IsReady { get; }
    string Status { get; }
    /// <summary>Rápido o bastante para transcrever várias vezes enquanto a pessoa ainda fala.</summary>
    bool IsFast => false;
    /// <summary>Transcreve PCM 16-bit little-endian mono 16 kHz.</summary>
    Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<byte> pcm16Mono16k, CancellationToken ct = default);
}

public interface ITextToSpeech
{
    string Status { get; }
    /// <summary>Começa a gerar a fala na hora e entrega em pedaços WAV, na ordem. Sem voz disponível, termina vazio: fica a legenda.</summary>
    System.Threading.Channels.ChannelReader<byte[]> Speak(string text, CancellationToken ct = default, string language = "pt");
}
