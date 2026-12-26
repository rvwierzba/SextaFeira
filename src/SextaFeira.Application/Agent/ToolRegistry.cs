using System.Collections.Concurrent;
using System.Net;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>Junta ferramentas embutidas e as descobertas dinamicamente (servidores MCP).</summary>
public sealed class ToolRegistry
{
    private readonly IEnumerable<ITool> _builtin;
    private readonly IEnumerable<IToolProvider> _providers;
    private readonly ISettingsStore _settings;

    public ToolRegistry(IEnumerable<ITool> builtin, IEnumerable<IToolProvider> providers, ISettingsStore settings)
    {
        _builtin = builtin;
        _providers = providers;
        _settings = settings;
    }

    public IReadOnlyList<ITool> GetAll()
    {
        var selfCode = _settings.Current.SelfCode.Enabled;
        var all = _builtin
            .Where(t => selfCode || t.Source != "code")
            .Concat(_providers.SelectMany(p => p.GetTools()));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ITool>();
        foreach (var t in all)
            if (seen.Add(t.Spec.Name)) result.Add(t);
        return result;
    }

}

/// <summary>
/// Escolhe a ordem dos cérebros. No modo "auto" usa os gratuitos que tiverem chave (Groq, Gemma) e termina no
/// modelo local. Serviços pagos (OpenAI, Anthropic) só entram se o usuário os escolher explicitamente.
/// </summary>
public sealed class EngineRouter
{
    public const string Auto = "auto";
    private static readonly string[] FreeCloudOrder = ["groq", "gemini"];

    private readonly IReadOnlyList<IChatEngine> _engines;
    private readonly ISettingsStore _settings;
    private readonly ConcurrentDictionary<string, DateTime> _coolingUntil = new();

    public EngineRouter(IEnumerable<IChatEngine> engines, ISettingsStore settings)
    {
        _engines = engines.ToList();
        _settings = settings;
        settings.Changed += _ => _coolingUntil.Clear(); // chave nova: tenta de novo já
    }

    public IReadOnlyList<IChatEngine> All => _engines;

    public IChatEngine Local => _engines.First(e => e.IsLocal);

    /// <summary>Há um cérebro na nuvem ligado, mesmo que agora esteja descansando de uma falha.</summary>
    public bool HasCloud => ResolveChain().Any(e => !e.IsLocal);

    public IChatEngine ResolveActive() => ResolveChain()[0];

    /// <summary>Cérebros a tentar neste turno, em ordem. Nunca vazia.</summary>
    public IReadOnlyList<IChatEngine> ResolveChain()
    {
        var chosen = Find(_settings.Current.ActiveEngine);
        if (chosen != null)
            return chosen.IsLocal || !_settings.Current.FallbackToLocal || !Local.IsConfigured ? [chosen] : [chosen, Local];

        var chain = FreeCloudOrder.Select(Find).OfType<IChatEngine>().Where(e => e.IsConfigured).ToList();
        if (Local.IsConfigured || chain.Count == 0) chain.Add(Local); // no celular ele pode não ter sido baixado
        // Quem acabou de falhar (limite atingido, fora do ar) vai para o fim da fila por um tempo.
        return chain.OrderBy(e => _coolingUntil.TryGetValue(e.Id, out var until) && until > DateTime.UtcNow ? 1 : 0).ToList();
    }

    public void ReportFailure(IChatEngine engine, Exception ex)
    {
        var limited = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };
        var offline = ex is HttpRequestException { StatusCode: null }; // sem internet falha na hora: vale tentar logo, ela pode ter voltado
        // Limite por minuto: volta para ele assim que abrir, e não dois minutos depois.
        _coolingUntil[engine.Id] = DateTime.UtcNow + (ex.Data[ChatFailure.RetryAfter] is TimeSpan wait ? wait : TimeSpan.FromSeconds(limited ? 120 : offline ? 10 : 30));
    }

    public IChatEngine? Find(string id) =>
        _engines.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
}
