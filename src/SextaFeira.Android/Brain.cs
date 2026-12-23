using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;
using SextaFeira.Infrastructure.Voice;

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

    public LightEar Ear { get; } = new();
    public ErinomeVoice Voice { get; }

    public static ModelFile Model => ModelFile.Lfm3Brazilian;
    public string ModelFolder { get; }
    public FastCores Cores { get; } = FastCores.Detect();
    public ISettingsStore Settings { get; }
    public FileConversationStore Conversations { get; }
    public IHttpClientFactory Http => _http;
    /// <summary>Velocidade de cada pedido ao modelo.</summary>
    public event Action<EngineSpeed>? Measured;
    public TimeSpan LoadTime => _server.LoadTime;
    public int? ServerProcess => _server.ProcessId;
    public string ServerLog => _server.Log;
    public bool ModelReady => ModelDownloader.IsReady(Model, ModelFolder);

    public Brain(string data, string models, string nativeLibraries)
    {
        ModelFolder = models;
        DataPaths.Initialize(data);
        Settings = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance);
        Conversations = new FileConversationStore(NullLogger<FileConversationStore>.Instance);
        Voice = new ErinomeVoice(_http, NullLogger<ErinomeVoice>.Instance);
        _server = new LlamaServerProcess(Path.Combine(nativeLibraries, "libllama_server_exec.so"), ModelDownloader.PathOf(Model, models), Cores);
    }

    public Task DownloadAsync(IProgress<long> progress, CancellationToken ct) => new ModelDownloader(_http).EnsureAsync(Model, ModelFolder, progress, ct);

    public async Task StartAsync(CancellationToken ct)
    {
        await _server.StartAsync(_http, ct);
        var engine = new LlamaServerEngine(_http, Model.Name, _server.BaseUrl, _server.ApiKey);
        engine.Measured += s => Measured?.Invoke(s);
        var memory = new FileMemoryStore(null, NullLogger<FileMemoryStore>.Instance);
        var tools = BuiltinTools.Create(_http, memory, Settings)
            .Concat(PersonalTools.Create(new ReminderStore(), new ListStore()).Where(t => !NotYet.Contains(t.Spec.Name))).ToList();
        _agent = new ConversationAgent(new EngineRouter([engine], Settings), new ToolRegistry(tools, [], Settings), memory, Settings, NullLogger<ConversationAgent>.Instance);
    }

    public ConversationAgent Agent => _agent ?? throw new InvalidOperationException("O modelo ainda não carregou.");

    // ── Voz e ouvido: um download só ──────────────────────────

    public static long SpeechSize => ErinomeVoice.Files.Concat(LightEar.Files).Sum(f => f.Size);
    public static bool SpeechDownloaded => ModelDownloader.AllReady(ErinomeVoice.Files, ErinomeVoice.Folder) && ModelDownloader.AllReady(LightEar.Files, LightEar.Folder);
    public static long SpeechDone => LightEar.Files.Sum(f => ModelDownloader.Downloaded(f, LightEar.Folder)) + ErinomeVoice.Files.Sum(f => ModelDownloader.Downloaded(f, ErinomeVoice.Folder));

    public async Task DownloadSpeechAsync(Action<long> done, CancellationToken ct)
    {
        var downloader = new ModelDownloader(_http);
        var ear = LightEar.Files.Sum(f => f.Size);
        await downloader.EnsureAllAsync(LightEar.Files, LightEar.Folder, new Report(done), ct); // o menor primeiro
        await downloader.EnsureAllAsync(ErinomeVoice.Files, ErinomeVoice.Folder, new Report(d => done(ear + d)), ct);
    }

    /// <summary>Avisa na hora e na ordem; o Progress do .NET pode entregar fora de ordem.</summary>
    private sealed class Report(Action<long> to) : IProgress<long> { void IProgress<long>.Report(long value) => to(value); }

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

    public void Dispose() { _server.Dispose(); Voice.Dispose(); Ear.Dispose(); }
}
