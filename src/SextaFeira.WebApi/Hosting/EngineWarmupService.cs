using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Learning;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.WebApi.Realtime;
using SextaFeira.Infrastructure.Realtime;

namespace SextaFeira.WebApi.Hosting;

/// <summary>
/// Carrega o modelo local na GPU e pré-processa o prompt fixo assim que o servidor sobe,
/// para a primeira resposta não demorar 20-30 segundos.
/// </summary>
public sealed class EngineWarmupService : BackgroundService
{
    private readonly EngineRouter _router;
    private readonly ToolRegistry _tools;
    private readonly ISettingsStore _settings;
    private readonly ISpeechToText _stt;
    private readonly AssistantSessionService _session;
    private readonly McpManager _mcp;
    private readonly Learner _learner;
    private readonly ExperienceMemory _experience;
    private readonly ILogger<EngineWarmupService> _logger;

    public EngineWarmupService(EngineRouter router, ToolRegistry tools, ISettingsStore settings, ISpeechToText stt, AssistantSessionService session, McpManager mcp, Learner learner, ExperienceMemory experience, ILogger<EngineWarmupService> logger)
    {
        _session = session;
        _mcp = mcp;
        _learner = learner;
        _experience = experience;
        _stt = stt;
        _router = router;
        _tools = tools;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); // deixa os servidores MCP começarem a conectar
        // Carregar Whisper (Vulkan) e o LLM (CUDA) na GPU ao mesmo tempo pode travar o driver: um de cada vez.
        for (var i = 0; i < 120 && !_stt.IsReady; i++) await Task.Delay(1000, stoppingToken);
        // As ferramentas de cada serviço entram no prompt: aquecer antes delas seria ler tudo duas vezes.
        for (var i = 0; i < 30 && _mcp.GetStatus().Any(s => s.State == "conectando"); i++) await Task.Delay(1000, stoppingToken);
        // Repete quando o prompt fixo muda (serviço conectado, outro modelo) e quando o modelo saiu da memória
        // (Ollama reiniciado). Sem isso, a primeira fala pagaria a leitura inteira.
        string? warmed = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            await _session.RenewIfIdleAsync();
            if (!_learner.Ready) await _learner.PrepareAsync(stoppingToken);
            else if (!_experience.Ready) await _experience.PrepareAsync(stoppingToken);
            else if (_learner.HasNews) await _session.WhenIdleAsync(ct => Task.Run(() => _learner.RetrainAsync(ct), ct), stoppingToken);
            // Com um cérebro na nuvem na frente, o local é só reserva: não ocupa a memória do computador à toa.
            if (_router.ResolveActive() is { IsLocal: true } engine)
            {
                var tools = ToolSelector.Select(_tools.GetAll(), []);
                var prompt = SystemPromptBuilder.BuildStatic(_settings.Current, tools, engine.CurrentModel);
                var key = prompt + string.Join('|', tools.Select(t => t.Spec.Name));
                if (warmed != null && !await engine.IsLoadedAsync(stoppingToken)) warmed = null;
                if ((warmed != key || _session.PrefetchPending) && (await engine.CheckHealthAsync(stoppingToken)).Available && await _session.PrefetchAsync(stoppingToken))
                {
                    warmed = key;
                    _logger.LogDebug("Modelo local {Model} pronto.", engine.CurrentModel);
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
