using System.Net;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Realtime;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;
using SextaFeira.Infrastructure.Voice;
using SextaFeira.WebApi.Hosting;
using SextaFeira.WebApi.Realtime;

var builder = WebApplication.CreateBuilder(args);

// Dados locais (configurações, memória, modelos, certificados) ficam em <repo>/data, fora do git.
var repoRoot = DataPaths.FindRepoRoot(builder.Environment.ContentRootPath);
DataPaths.Initialize(builder.Configuration["DataPath"] ?? Path.Combine(repoRoot ?? builder.Environment.ContentRootPath, "data"));

if (BackupService.ApplyWaiting(DataPaths.Root, DateTime.Now)) DataPaths.Initialize(DataPaths.Root);

var httpPort = builder.Configuration.GetValue("HttpPort", 5000);
var httpsPort = builder.Configuration.GetValue("HttpsPort", 5001);
// ListenOnLan=false restringe o servidor a este computador (sem microfones de outros dispositivos).
var listenOnLan = builder.Configuration.GetValue("ListenOnLan", true);
var bindAddress = listenOnLan ? IPAddress.Any : IPAddress.Loopback;
LanCertificate.Configure(builder.Configuration["PublicHosts"]);
var certificate = LanCertificate.LoadOrCreate();
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(bindAddress, httpPort);
    k.Listen(bindAddress, httpsPort, o => o.UseHttps(certificate));
});

// ── HTTP ──────────────────────────────────────────────────────────────────
builder.Services.AddHttpClient("llm", c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient("probe", c => c.Timeout = TimeSpan.FromSeconds(3));
builder.Services.AddHttpClient("web", c =>
{
    c.Timeout = TimeSpan.FromSeconds(20);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0 Safari/537.36");
    c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("pt-BR,pt;q=0.9");
    c.MaxResponseContentBufferSize = 5 * 1024 * 1024;
}).ConfigurePrimaryHttpMessageHandler(PublicOnlyHandler.Create).AddHttpMessageHandler(() => new TransientRetryHandler());

builder.Services.AddHttpClient("open-data", c =>
{
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("SextaFeira/3.0 (assistente pessoal local; .NET)");
}).AddHttpMessageHandler(() => new TransientRetryHandler());

builder.Services.AddHttpClient("linkedin", c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient("github", c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient("painel", c => c.Timeout = TimeSpan.FromSeconds(60)); // o Apps Script demora, e abre cada rascunho

// ── Núcleo ────────────────────────────────────────────────────────────────
builder.Services.AddSingleton<ISettingsStore, JsonSettingsStore>();

builder.Services.AddSingleton<OllamaEngine>();
builder.Services.AddSingleton<IChatEngine>(sp => sp.GetRequiredService<OllamaEngine>());
builder.Services.AddSingleton<IChatEngine, GroqEngine>();
builder.Services.AddSingleton<IChatEngine, GeminiEngine>();
builder.Services.AddSingleton<IChatEngine, OpenAiEngine>();
builder.Services.AddSingleton<IChatEngine, AnthropicEngine>();
builder.Services.AddSingleton<EngineRouter>();
builder.Services.AddSingleton<BrainSelector>();

builder.Services.AddSingleton<IMemoryStore>(sp => new FileMemoryStore(sp.GetRequiredService<OllamaEngine>().EmbedAsync, sp.GetRequiredService<ILogger<FileMemoryStore>>()));
builder.Services.AddSingleton(_ => new ReminderStore());
builder.Services.AddSingleton(_ => new ListStore());
builder.Services.AddSingleton(_ => new BackgroundTaskStore());
builder.Services.AddSingleton<IHouseRules>(_ => new HouseRulesStore());
builder.Services.AddSingleton<ILearningStore>(_ => new FileLearningStore());
builder.Services.AddSingleton<ITextEmbedder>(sp => new LocalEmbedder(sp.GetRequiredService<OllamaEngine>(), sp.GetRequiredService<ILogger<LocalEmbedder>>(),
    new VectorCache(DataPaths.Vectors, () => sp.GetRequiredService<ISettingsStore>().Current.Ollama.EmbeddingModel)));
builder.Services.AddSingleton<Learner>();
builder.Services.AddSingleton<IExperienceStore>(_ => new FileExperienceStore());
builder.Services.AddSingleton(sp => new ExperienceMemory(sp.GetRequiredService<ITextEmbedder>(), sp.GetRequiredService<IExperienceStore>(), sp.GetRequiredService<ILogger<ExperienceMemory>>()));
builder.Services.AddSingleton(sp => new FileConversationStore(sp.GetRequiredService<ILogger<FileConversationStore>>()));

builder.Services.AddSingleton(sp => new CodeTools(
    sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<IHostApplicationLifetime>(), builder.Environment.ContentRootPath));
builder.Services.AddSingleton<IEnumerable<ITool>>(sp =>
    BuiltinTools.Create(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IMemoryStore>(), sp.GetRequiredService<ISettingsStore>(),
            new PlaceFinder(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ILocator>()))
        .Concat(PersonalTools.Create(sp.GetRequiredService<ReminderStore>(), sp.GetRequiredService<ListStore>()))
        .Concat(HouseRulesTools.Create(sp.GetRequiredService<IHouseRules>(), sp.GetRequiredService<BackgroundTaskStore>()))
        .Append(sp.GetRequiredService<BrainSelector>().CreateTool())
        .Append(sp.GetRequiredService<ConnectionService>().CreateTool())
        .Append(ComputerTools.StatusTool())
        .Concat(sp.GetRequiredService<CodeTools>().Create())
        .ToList());

builder.Services.AddSingleton(_ => new SecretFiles());
builder.Services.AddSingleton(sp => new ConnectionStore(files: sp.GetRequiredService<SecretFiles>(), shared: field => builder.Configuration[$"ServiceApps:{field}"]));
builder.Services.AddSingleton<LoginCallbacks>();
builder.Services.AddSingleton<DirectLogins>();
builder.Services.AddSingleton<ConnectionService>();
builder.Services.AddSingleton<McpManager>();
builder.Services.AddSingleton<IToolProvider>(sp => sp.GetRequiredService<McpManager>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<McpManager>());

builder.Services.AddSingleton<ProgrammerBridge>();
builder.Services.AddSingleton<IProgrammerBridge>(sp => sp.GetRequiredService<ProgrammerBridge>());
builder.Services.AddSingleton<IToolProvider, ProgrammerTools>();
builder.Services.AddSingleton<IRemoteProgrammer>(sp => sp.GetRequiredService<ProgrammerBridge>());
builder.Services.AddSingleton<RemoteCode>();
builder.Services.AddSingleton<RemoteCodeDesk>();
builder.Services.AddHostedService<RemoteCodeWorker>();
builder.Services.AddSingleton<IComputerBridge>(sp => sp.GetRequiredService<ProgrammerBridge>());
builder.Services.AddSingleton<SpotifyPlayer>();
builder.Services.AddSingleton<LinkedInPoster>();
builder.Services.AddSingleton<AutomationPanel>();
builder.Services.AddSingleton<IToolProvider, PanelTools>();
builder.Services.AddSingleton<SiteFinder>();
builder.Services.AddSingleton<IPageWindow>(sp => sp.GetRequiredService<ProgrammerBridge>());
builder.Services.AddSingleton<IToolProvider, PageTools>();
builder.Services.AddSingleton<ComputerTools>();
builder.Services.AddSingleton<IToolProvider>(sp => sp.GetRequiredService<ComputerTools>());

builder.Services.AddSingleton<ToolRegistry>();
builder.Services.AddSingleton<ConversationAgent>();
builder.Services.AddHostedService<EngineWarmupService>();

// ── Voz ───────────────────────────────────────────────────────────────────
builder.Services.AddSingleton<WhisperSpeechToText>();
builder.Services.AddSingleton<ParakeetSpeechToText>();
builder.Services.AddSingleton<ISpeechToText>(sp => sp.GetRequiredService<ParakeetSpeechToText>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ParakeetSpeechToText>());
builder.Services.AddSingleton(sp => new WorldVoice(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ILogger<WorldVoice>>(), () => sp.GetRequiredService<ISettingsStore>().Current.Voice.OtherLanguages ?? true));
builder.Services.AddSingleton<ErinomeVoice>();
builder.Services.AddSingleton<ITextToSpeech>(sp => sp.GetRequiredService<ErinomeVoice>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ErinomeVoice>());

// ── Tempo real ────────────────────────────────────────────────────────────
builder.Services.AddSingleton<BrowserLocator>();
builder.Services.AddSingleton<ILocator>(sp => sp.GetRequiredService<BrowserLocator>());
builder.Services.AddSingleton<IScreens, SignalRScreens>();
builder.Services.AddSingleton(WebSession.Create);
builder.Services.AddHostedService<ReminderWorker>();
builder.Services.AddHostedService<BackgroundTaskWorker>();
builder.Services.AddHostedService<ProgrammerAnnouncer>();
builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 16 * 1024 * 1024; // falas longas em PCM
    o.EnableDetailedErrors = builder.Environment.IsDevelopment();
});
builder.Services.AddControllers();

var app = builder.Build();

app.UseMiddleware<LocalAccessMiddleware>();
app.UseDefaultFiles();
// .onnx não está na lista padrão de tipos; sem isso o detector de voz do HUD recebe o index.html no lugar do modelo.
var contentTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
contentTypes.Mappings[".onnx"] = "application/octet-stream";
contentTypes.Mappings[".mjs"] = "text/javascript";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypes });
app.MapControllers();
app.MapHub<AssistantHub>("/hubs/assistant");
app.MapHub<CompanionHub>("/hubs/companion", o => o.ApplicationMaxBufferSize = 1024 * 1024);
app.MapFallbackToFile("index.html");

app.Lifetime.ApplicationStarted.Register(() =>
{
    var log = app.Services.GetRequiredService<ILogger<Program>>();
    log.LogInformation("Sexta-Feira no ar. Neste computador: http://localhost:{Http}", httpPort);
    if (listenOnLan && LanCertificate.PublicHosts.Count == 0 && Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true")
        log.LogWarning("Rodando em container: os IPs abaixo são internos. Defina PUBLIC_HOSTS com o IP do servidor na sua rede (ex.: PUBLIC_HOSTS=192.168.1.50).");
    foreach (var host in listenOnLan ? LanCertificate.AdvertisedHosts() : [])
        log.LogInformation("Outros dispositivos da rede: https://{Host}:{Https}  (aceite o aviso de certificado)", host, httpsPort);
});

app.Run();
