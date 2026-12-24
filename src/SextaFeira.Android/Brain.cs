using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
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
    private static readonly HashSet<string> NotYet = ["set_timer", "set_reminder", "list_reminders", "cancel_reminder", "background_search"];

    private readonly IHttpClientFactory _http = Clients();
    private readonly LlamaServerProcess _server, _vectors;
    private readonly LocalEmbedder _embedder;
    private readonly HouseRulesStore _rules;

    public PhoneEar Ear { get; } = new();
    /// <summary>O mesmo aprendizado da web: treina neste aparelho, com o que a pessoa fala com ele.</summary>
    public Learner Learner { get; }
    public ExperienceMemory Experience { get; }
    public ErinomeVoice Voice { get; }
    public WorldVoice World { get; }

    public ConversationAgent Agent { get; }
    public EngineRouter Router { get; }
    public BrainSelector Selector { get; }
    /// <summary>O modelo deste celular: o cérebro inteiro sem a chave do Google, e a reserva com ela.</summary>
    public SleepingEngine Local { get; }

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

    public Brain(string data, string models, string nativeLibraries, ISecretBox? vault = null)
    {
        ModelFolder = models;
        DataPaths.Initialize(data);
        Settings = new JsonSettingsStore(NullLogger<JsonSettingsStore>.Instance, box: vault);
        Conversations = new FileConversationStore(NullLogger<FileConversationStore>.Instance);
        World = new WorldVoice(_http, NullLogger<WorldVoice>.Instance, () => OtherLanguages);
        Voice = new ErinomeVoice(_http, NullLogger<ErinomeVoice>.Instance, World);
        var executable = Path.Combine(nativeLibraries, "libllama_server_exec.so");
        var build = $"{new FileInfo(executable) switch { { Exists: true } f => f.Length, _ => 0 }}"; // outro motor, outro formato de leitura guardada
        _server = new LlamaServerProcess(executable, ModelDownloader.PathOf(Model, models), Cores, readings: DataPaths.Readings);
        _vectors = new LlamaServerProcess(executable, ModelDownloader.PathOf(ModelFile.EmbeddingGemma, DataPaths.Models), Cores, ServerRole.Vectors);
        _embedder = new LocalEmbedder((texts, ct) => LocalEmbedder.FromServerAsync(_http, _vectors, texts, ct), NullLogger<LocalEmbedder>.Instance, new VectorCache(DataPaths.Vectors, () => ModelFile.EmbeddingGemma.Name));
        _rules = new HouseRulesStore();
        Learner = new Learner(_embedder, new FileLearningStore(), NullLogger<Learner>.Instance);
        Experience = new ExperienceMemory(_embedder, new FileExperienceStore(), NullLogger<ExperienceMemory>.Instance);
        Local = new SleepingEngine(Model.Name, () => ModelReady, _server, () =>
        {
            var engine = new LlamaServerEngine(_http, Model.Name, _server.BaseUrl, _server.ApiKey, new Readings(DataPaths.Readings, build));
            engine.Measured += s => Measured?.Invoke(s);
            return engine;
        }, _http);
        Router = new EngineRouter([new GeminiEngine(_http, Settings), Local], Settings);
        Selector = new BrainSelector(Router, Settings);
        var memory = new FileMemoryStore((texts, ct) => LocalEmbedder.FromServerAsync(_http, _vectors, texts, ct), NullLogger<FileMemoryStore>.Instance);
        var tools = BuiltinTools.Create(_http, memory, Settings)
            .Concat(PersonalTools.Create(new ReminderStore(), new ListStore()))
            .Concat(HouseRulesTools.Create(_rules, new BackgroundTaskStore())).Where(t => !NotYet.Contains(t.Spec.Name)).Append(Selector.CreateTool()).ToList();
        Agent = new ConversationAgent(Router, new ToolRegistry(tools, [], Settings), memory, Settings, NullLogger<ConversationAgent>.Instance, Learner, _rules, Experience);
    }

    public Task DownloadAsync(IProgress<long> progress, CancellationToken ct) => new ModelDownloader(_http).EnsureAsync(Model, ModelFolder, progress, ct);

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

    // ── O que a web tem a mais: ouvido grande e aprendizado ───

    /// <summary>Ouvir e falar outras línguas. Aqui começa desligado: na memória do celular só cabe um ouvido grande, e o brasileiro ouve melhor o português.</summary>
    public bool OtherLanguages => Settings.Current.Voice.OtherLanguages ?? false;
    public string BestEar => OtherLanguages ? WorldEar.Folder : Parakeet.Folder;
    private long EarSize => OtherLanguages ? WorldEar.Size + WorldVoice.Size : Parakeet.Size;
    private long EarDone => OtherLanguages ? WorldEar.Downloaded + WorldVoice.Downloaded : Parakeet.Downloaded;
    public long ExtraSize => ModelFile.EmbeddingGemma.Size + EarSize;
    public long ExtraDone => ModelDownloader.Downloaded(ModelFile.EmbeddingGemma, DataPaths.Models) + EarDone;
    public long LanguagesMissing => WorldEar.Size + WorldVoice.Size - WorldEar.Downloaded - WorldVoice.Downloaded;
    public bool BestEarDownloaded => EarDone == EarSize;
    public static bool LearningDownloaded => ModelDownloader.IsReady(ModelFile.EmbeddingGemma, DataPaths.Models);
    public int? VectorsProcess => _vectors.ProcessId;

    /// <param name="learningReady">Chamado quando o aprendizado, que vem primeiro, já dá para usar.</param>
    public async Task DownloadExtraAsync(Action<long> done, Action learningReady, CancellationToken ct)
    {
        var downloader = new ModelDownloader(_http);
        await downloader.EnsureAsync(ModelFile.EmbeddingGemma, DataPaths.Models, new Report(done), ct);
        learningReady();
        var before = ModelFile.EmbeddingGemma.Size;
        if (OtherLanguages)
        {
            if (!ModelDownloader.AllReady(WorldVoice.Files, WorldVoice.Folder)) await downloader.EnsureAllAsync(WorldVoice.Files, WorldVoice.Folder, new Report(d => done(before + d)), ct);
            before += WorldVoice.Size;
        }
        var (files, folder) = OtherLanguages ? (WorldEar.Files, WorldEar.Folder) : (Parakeet.Files, Parakeet.Folder);
        if (!Parakeet.IsPrepared(folder)) await downloader.EnsureAllAsync(files, folder, new Report(d => done(before + d)), ct);
    }

    /// <summary>Liga os vetores, se preciso, e prepara o que ela já aprendeu. Falso se ainda não deu.</summary>
    public async Task<bool> PrepareLearningAsync(CancellationToken ct)
    {
        if (_vectors.ProcessId == null) { await _vectors.StartAsync(_http, ct); _embedder.Retry(); }
        return await Learner.PrepareAsync(ct) && await Experience.PrepareAsync(ct);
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

    /// <summary>Tira os vetores da memória; o que ela aprendeu continua guardado.</summary>
    public void StopLearning() => _vectors.Stop();

    public void Dispose() { Local.Dispose(); _vectors.Dispose(); Voice.Dispose(); World.Dispose(); Ear.Dispose(); }
}
