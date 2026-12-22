using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.Android;

/// <summary>
/// Monta no celular o mesmo cérebro da web: agente, instruções, memória e ferramentas são os arquivos comuns.
/// Aqui só muda quem roda o modelo.
/// </summary>
public sealed class Brain : IDisposable
{
    // Timer e lembrete precisam tocar com o aplicativo fechado, e isso ainda não existe aqui: prometer seria mentira.
    private static readonly HashSet<string> NotYet = ["set_timer", "set_reminder", "list_reminders", "cancel_reminder"];

    private readonly IHttpClientFactory _http = Clients();
    private readonly LlamaServerProcess _server;
    private ConversationAgent? _agent;
    private Conversation _conversation = New();

    public static ModelFile Model => ModelFile.Lfm3Brazilian;
    public string ModelFolder { get; }
    public FastCores Cores { get; } = FastCores.Detect();
    public LlamaServerEngine? Engine { get; private set; }
    public TimeSpan LoadTime => _server.LoadTime;
    public int? ServerProcess => _server.ProcessId;
    public string ServerLog => _server.Log;
    public bool ModelReady => ModelDownloader.IsReady(Model, ModelFolder);

    public Brain(string data, string models, string nativeLibraries)
    {
        ModelFolder = models;
        DataPaths.Initialize(data);
        _server = new LlamaServerProcess(Path.Combine(nativeLibraries, "libllama_server_exec.so"), ModelDownloader.PathOf(Model, models), Cores);
    }

    public Task DownloadAsync(IProgress<long> progress, CancellationToken ct) => new ModelDownloader(_http).EnsureAsync(Model, ModelFolder, progress, ct);

    public async Task StartAsync(CancellationToken ct)
    {
        await _server.StartAsync(_http, ct);
        Engine = new LlamaServerEngine(_http, Model.Name, _server.BaseUrl, _server.ApiKey);
        var settings = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance);
        var memory = new FileMemoryStore(null, NullLogger<FileMemoryStore>.Instance);
        var tools = BuiltinTools.Create(_http, memory, settings)
            .Concat(PersonalTools.Create(new ReminderStore(), new ListStore()).Where(t => !NotYet.Contains(t.Spec.Name))).ToList();
        _agent = new ConversationAgent(new EngineRouter([Engine], settings), new ToolRegistry(tools, [], settings), memory, settings, NullLogger<ConversationAgent>.Instance);
    }

    /// <summary>Lê as instruções antes da primeira pergunta, para ela não pagar essa espera.</summary>
    public Task ReadAheadAsync(CancellationToken ct) => _agent!.PrefetchAsync(_conversation, ct);

    public IAsyncEnumerable<AgentEvent> AskAsync(string text, CancellationToken ct) =>
        _agent!.RunTurnAsync(_conversation, text, new ToolContext(_conversation.Id, null), addressed: true, ct: ct);

    public void NewConversation() => _conversation = New();
    private static Conversation New() => new(Guid.NewGuid().ToString("N"));

    /// <summary>As mesmas regras de rede do servidor. SocketsHttpHandler evita o bloqueio do Android a http://127.0.0.1.</summary>
    private static IHttpClientFactory Clients()
    {
        var services = new ServiceCollection();
        services.AddHttpClient("llm", c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler());
        services.AddHttpClient("probe", c => c.Timeout = TimeSpan.FromSeconds(3)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler());
        services.AddHttpClient("web", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(20);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0 Mobile Safari/537.36");
            c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("pt-BR,pt;q=0.9");
            c.MaxResponseContentBufferSize = 5 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(PublicOnlyHandler.Create).AddHttpMessageHandler(() => new TransientRetryHandler());
        services.AddHttpClient("open-data", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SextaFeira/3.0 (assistente pessoal local; .NET)");
        }).ConfigurePrimaryHttpMessageHandler(PublicOnlyHandler.Create).AddHttpMessageHandler(() => new TransientRetryHandler());
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
    }

    public void Dispose() => _server.Dispose();
}
