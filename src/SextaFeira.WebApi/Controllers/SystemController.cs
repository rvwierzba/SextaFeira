using Microsoft.AspNetCore.Mvc;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Engines;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.WebApi.Hosting;
using SextaFeira.WebApi.Realtime;
using SextaFeira.Infrastructure.Realtime;

namespace SextaFeira.WebApi.Controllers;

[ApiController]
[Route("api")]
public sealed class SystemController : ControllerBase
{
    private const string Mask = "••••";

    private readonly ISettingsStore _settings;
    private readonly EngineRouter _router;
    private readonly ToolRegistry _tools;
    private readonly ISpeechToText _stt;
    private readonly ITextToSpeech _tts;
    private readonly McpManager _mcp;
    private readonly IMemoryStore _memory;
    private readonly AssistantSessionService _session;
    private readonly IConfiguration _config;

    public SystemController(ISettingsStore settings, EngineRouter router, ToolRegistry tools, ISpeechToText stt, ITextToSpeech tts,
        McpManager mcp, IMemoryStore memory, AssistantSessionService session, IConfiguration config)
    {
        _settings = settings;
        _router = router;
        _tools = tools;
        _stt = stt;
        _tts = tts;
        _mcp = mcp;
        _memory = memory;
        _session = session;
        _config = config;
    }

    /// <summary>Estado real de tudo: engines, voz, MCP, dispositivos e endereços de rede.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var engines = await Task.WhenAll(_router.All.Select(async e =>
        {
            var h = await e.CheckHealthAsync(ct);
            return new { e.Id, e.DisplayName, e.IsLocal, model = e.CurrentModel, h.Available, h.Detail, h.Models };
        }));
        var httpsPort = _config.GetValue("HttpsPort", 5001);
        var tools = _tools.GetAll();
        return Ok(new
        {
            activeEngine = _router.ResolveActive().Id,
            cloudBrain = _router.HasCloud,
            brainReady = _router.ResolveChain().Any(e => engines.First(x => x.Id == e.Id).Available),
            canConfigure = LocalAccessMiddleware.IsAdmin(HttpContext),
            canShareKey = LocalAccessMiddleware.IsThisComputer(HttpContext) && _settings.Current.Gemini.ApiKey.Length > 0,
            engines,
            stt = new { ready = _stt.IsReady, status = _stt.Status },
            tts = new { status = _tts.Status },
            mcp = _mcp.GetStatus(),
            tools = tools.Select(t => new { t.Spec.Name, t.Source }),
            devices = _session.Devices.Select(d => new { d.DeviceId, d.Name, d.Kind, d.MicActive }),
            lanUrls = _config.GetValue("ListenOnLan", true)
                ? LanCertificate.AdvertisedHosts().Select(host => $"https://{host}:{httpsPort}")
                : [],
        });
    }

    [HttpGet("settings")]
    public IActionResult GetSettings() => Ok(MaskKeys(JsonSettingsStore.Clone(_settings.Current)));

    [HttpPut("settings")]
    public async Task<IActionResult> SaveSettings([FromBody] AssistantSettings incoming, CancellationToken ct)
    {
        var current = _settings.Current;
        // Campos mascarados significam "não alterar".
        incoming.Groq.ApiKey = Unmask(incoming.Groq.ApiKey, current.Groq.ApiKey);
        incoming.OpenAI.ApiKey = Unmask(incoming.OpenAI.ApiKey, current.OpenAI.ApiKey);
        incoming.Anthropic.ApiKey = Unmask(incoming.Anthropic.ApiKey, current.Anthropic.ApiKey);
        incoming.Gemini.ApiKey = Unmask(incoming.Gemini.ApiKey, current.Gemini.ApiKey);
        if (incoming.ActiveEngine != EngineRouter.Auto && _router.Find(incoming.ActiveEngine) == null)
            return BadRequest(new { error = $"Engine desconhecida: {incoming.ActiveEngine}" });

        await _settings.SaveAsync(incoming, ct);
        return Ok(MaskKeys(JsonSettingsStore.Clone(incoming)));
    }

    public sealed record BrainChange(string? Model, string? Engine);

    /// <summary>Cérebro em uso e os modelos que dá para escolher.</summary>
    [HttpGet("brain")]
    public async Task<IActionResult> GetBrain([FromServices] BrainSelector brain, [FromQuery] string? engine, CancellationToken ct)
    {
        if (engine != null && _router.Find(engine) == null) return NotFound(new { error = "Engine desconhecida." });
        var b = await brain.DescribeAsync(engine, ct);
        return Ok(new { b.Engine, b.DisplayName, b.Model, b.Models, b.Unavailable, canConfigure = LocalAccessMiddleware.IsAdmin(HttpContext) });
    }

    [HttpPut("brain")]
    public async Task<IActionResult> SetBrain([FromServices] BrainSelector brain, [FromBody] BrainChange change, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(change.Model) && string.IsNullOrWhiteSpace(change.Engine))
            return BadRequest(new { error = "Informe o modelo ou o serviço." });
        var (ok, message) = await brain.SwitchAsync(change.Engine, change.Model, ct);
        return ok ? Ok(new { message }) : BadRequest(new { error = char.ToUpper(message[0]) + message[1..] });
    }

    public sealed record GemmaKey(string? Key);

    /// <summary>Liga o Gemma, do Google: a chave só é guardada se ele responder com ela.</summary>
    [HttpPut("brain/gemma")]
    public async Task<IActionResult> ConnectGemma([FromServices] BrainSelector brain, [FromBody] GemmaKey body, CancellationToken ct)
    {
        var (ok, message) = await brain.ConnectGemmaAsync(body.Key, ct);
        return ok ? Ok(new { message }) : BadRequest(new { error = message });
    }

    /// <summary>A chave, para o QR code que o aplicativo lê. É o único lugar que a devolve, e só para este computador.</summary>
    [HttpPost("brain/gemma/phone")]
    [ResponseCache(NoStore = true)]
    public IActionResult KeyForPhone()
    {
        if (!LocalAccessMiddleware.IsThisComputer(HttpContext)) return StatusCode(StatusCodes.Status403Forbidden, new { error = "Por segurança, isto só funciona no computador onde ela roda, em http://localhost:5000." });
        return _settings.Current.Gemini.ApiKey is { Length: > 0 } key ? Ok(new { key }) : NotFound(new { error = "Ainda não há chave do Google cadastrada aqui." });
    }

    /// <summary>Faz um pedido mínimo de verdade ao cérebro escolhido, para validar chave e modelo.</summary>
    [HttpPost("engines/{id}/test")]
    public async Task<IActionResult> TestEngine(string id, CancellationToken ct)
    {
        if (_router.Find(id) is not { } engine) return NotFound(new { error = "Engine desconhecida." });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var text = new System.Text.StringBuilder();
            await foreach (var e in engine.StreamChatAsync(new ChatRequest("Responda em português.", [AgentMessage.User("Diga apenas: funcionando")], [], MaxTokens: 200), timeout.Token))
                if (e is TextDelta d) text.Append(d.Text);
            return Ok(new { ok = text.Length > 0, detail = text.Length > 0 ? $"Respondeu em {sw.Elapsed.TotalSeconds:0.0} s." : "Conectou, mas a resposta veio vazia." });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { return Ok(new { ok = false, detail = ex.Message }); }
    }

    [HttpGet("conversations")]
    public IActionResult Conversations() => Ok(new { current = _session.Conversation.Id, items = _session.ListConversations() });

    [HttpGet("mcp/config")]
    public IActionResult GetMcpConfig() => Content(_mcp.ReadConfigText(), "application/json");

    [HttpPut("mcp/config")]
    public async Task<IActionResult> SaveMcpConfig(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var json = await reader.ReadToEndAsync(ct);
        try { await _mcp.SaveConfigTextAsync(json, ct); }
        catch (Exception ex) { return BadRequest(new { error = $"JSON inválido: {ex.Message}" }); }
        return Ok(_mcp.GetStatus());
    }

    [HttpPost("mcp/reload")]
    public async Task<IActionResult> ReloadMcp(CancellationToken ct)
    {
        await _mcp.ReloadAsync();
        return Ok(_mcp.GetStatus());
    }

    [HttpGet("memory")]
    public async Task<IActionResult> ListMemory(CancellationToken ct) => Ok(await _memory.ListAsync(ct));

    [HttpDelete("memory/{id}")]
    public async Task<IActionResult> DeleteMemory(string id, CancellationToken ct) =>
        await _memory.DeleteAsync(id, ct) ? NoContent() : NotFound();

    /// <summary>Teste rápido da voz: /api/tts?text=Olá. Devolve os pedaços WAV em base64, como a conversa.</summary>
    [HttpGet("tts")]
    public async Task<IActionResult> Tts([FromQuery] string text, CancellationToken ct)
    {
        if (text.Length > 500) return BadRequest(new { error = "Texto longo demais para o teste." });
        var parts = new List<string>();
        await foreach (var wav in _tts.Speak(text, ct).ReadAllAsync(ct)) parts.Add(Convert.ToBase64String(wav));
        return parts.Count > 0 ? Ok(parts) : StatusCode(503, new { error = _tts.Status });
    }

    /// <summary>Certificado da rede local, para instalar como confiável no celular (opcional).</summary>
    [HttpGet("/sextafeira-lan.crt")]
    public IActionResult Certificate() =>
        System.IO.File.Exists(LanCertificate.CrtPath)
            ? PhysicalFile(LanCertificate.CrtPath, "application/x-x509-ca-cert", "sextafeira-lan.crt")
            : NotFound();

    private static AssistantSettings MaskKeys(AssistantSettings s)
    {
        s.Groq.ApiKey = MaskKey(s.Groq.ApiKey);
        s.OpenAI.ApiKey = MaskKey(s.OpenAI.ApiKey);
        s.Anthropic.ApiKey = MaskKey(s.Anthropic.ApiKey);
        s.Gemini.ApiKey = MaskKey(s.Gemini.ApiKey);
        return s;
    }

    private static string MaskKey(string key) => string.IsNullOrEmpty(key) ? "" : Mask + key[^Math.Min(4, key.Length)..];

    private static string Unmask(string incoming, string current) =>
        incoming.StartsWith(Mask, StringComparison.Ordinal) ? current : incoming.Trim();
}
