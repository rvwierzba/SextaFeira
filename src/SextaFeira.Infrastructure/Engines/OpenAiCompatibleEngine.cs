using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>
/// Engine para qualquer API compatível com OpenAI Chat Completions (streaming SSE + tool calling).
/// Usada para Groq, ChatGPT (OpenAI) e Gemini (endpoint OpenAI-compatível do Google).
/// </summary>
public abstract class OpenAiCompatibleEngine : IChatEngine
{
    private readonly IHttpClientFactory _http;
    protected readonly ISettingsStore Settings;

    protected OpenAiCompatibleEngine(IHttpClientFactory http, ISettingsStore settings)
    {
        _http = http;
        Settings = settings;
    }

    public abstract string Id { get; }
    public abstract string DisplayName { get; }
    public bool IsLocal => false;
    public virtual bool MayStudyContent => false;
    public string CurrentModel => Config.Model;

    protected abstract CloudEngineSettings Config { get; }
    protected abstract string? EnvironmentApiKey { get; }
    protected virtual bool SupportsStreamUsage => true;
    protected virtual string MaxTokensField => "max_tokens";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Esforço de raciocínio enviado ao modelo (baixo = resposta rápida para voz). Nulo = não envia.</summary>
    protected virtual string? ReasoningEffort(string model) => null;

    /// <summary>Metadados a devolver junto de uma chamada de ferramenta do histórico.</summary>
    protected virtual JsonNode? ToolCallExtra(ToolCall call, bool firstInMessage, string model) => null;

    /// <summary>Modelos equivalentes, usados quando o escolhido está sobrecarregado, sem cota ou demora demais.</summary>
    protected virtual IReadOnlyList<string> BackupModels => [];

    /// <summary>Quanto esperar o primeiro modelo antes de pôr o reserva para correr junto.</summary>
    internal static TimeSpan HedgeDelay { get; set; } = TimeSpan.FromMilliseconds(1300);

    /// <summary>Modelos que pensam mais demoram mesmo; correr contra eles cedo anularia a escolha do usuário.</summary>
    protected virtual TimeSpan PatienceFor(string model) => HedgeDelay;

    /// <summary>Quanto o modelo aceita ler por minuto. Nulo: não há limite conhecido.</summary>
    protected virtual int? TokensPerMinute(string model) => null;
    private readonly MinuteBudget _budget = new();

    /// <summary>Cabe neste minuto? Perguntar antes sai mais barato do que ser recusado.</summary>
    private bool Fits(string model, int tokens) => TokensPerMinute(model) is not { } limit || _budget.Used(model) + tokens <= limit;

    protected const string AuthorField = "_modelo";
    private static readonly HttpRequestOptionsKey<string> ModelOption = new("modelo");
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _avoidUntil = new();

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Key, DateTime Until, string Reason)> _blocked = new();

    public IReadOnlyDictionary<string, string> UnavailableModels => _blocked
        .Where(b => b.Value.Key == ApiKey && b.Value.Until > DateTime.UtcNow).ToDictionary(b => b.Key, b => b.Value.Reason);

    /// <summary>Guarda só recusas que duram; sobrecarga e limite por minuto passam sozinhos.</summary>
    private void RememberRefusal(string model, string key, Exception ex)
    {
        var now = DateTime.UtcNow;
        // A cota diária do Google volta à meia-noite do Pacífico: 8h UTC (7h no horário de verão de lá).
        var reset = now.Date.AddHours(8);
        if (reset <= now) reset = reset.AddDays(1);
        (DateTime Until, string Reason)? refusal = ex.Data[QuotaField] switch
        {
            Quota.Day => (reset, "cota de hoje acabou"),
            Quota.None => (now.AddDays(1), "sem cota grátis"),
            Quota.NoCredit => (now.AddMinutes(10), "projeto sem créditos"),
            _ when ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } => (now.AddDays(1), "indisponível para a sua chave"),
            _ => null,
        };
        if (refusal is { } r) _blocked[model] = (key, r.Until, r.Reason);
    }

    protected string? ApiKey => string.IsNullOrWhiteSpace(Config.ApiKey) ? EnvironmentApiKey : Config.ApiKey;

    public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) =>
        Task.FromResult(string.IsNullOrWhiteSpace(ApiKey)
            ? new EngineHealth(false, $"Sem chave do {DisplayName}. Cole a chave nas configurações.")
            : new EngineHealth(true, $"{DisplayName} pronto ({CurrentModel})."));

    /// <summary>O serviço lista também modelos de imagem, voz etc.; aqui ficam só os que conversam.</summary>
    protected virtual bool IsChatModel(string model) => true;

    internal enum Quota { Minute, Day, None, NoCredit }
    private const string QuotaField = "cota";

    /// <summary>Lê no erro 429 do Google qual limite estourou (limite 0 = modelo fora do plano grátis).</summary>
    internal static Quota QuotaOf(string error) =>
        error.Contains("credits are depleted", StringComparison.OrdinalIgnoreCase) || error.Contains("prepayment credits", StringComparison.OrdinalIgnoreCase) ? Quota.NoCredit
        : System.Text.RegularExpressions.Regex.IsMatch(error, @"limit: 0\b") ? Quota.None
        : error.Contains("PerDay", StringComparison.OrdinalIgnoreCase) ? Quota.Day : Quota.Minute;

    /// <summary>O Google diz em quantos segundos o limite do minuto abre.</summary>
    internal static TimeSpan? RetryAfter(string error) =>
        System.Text.RegularExpressions.Regex.Match(error, @"""retryDelay"":\s*""(\d+)(\.\d+)?s""") is { Success: true } m ? TimeSpan.FromSeconds(Math.Min(int.Parse(m.Groups[1].Value) + 1, 90)) : null;

    private (string Key, DateTime Until, IReadOnlyList<string> Models)? _models;

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
    {
        if (ApiKey is not { Length: > 0 } key) return [];
        if (_models is { } cached && cached.Key == key && cached.Until > DateTime.UtcNow) return cached.Models;
        try
        {
            using var client = _http.CreateClient("llm");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var message = new HttpRequestMessage(HttpMethod.Get, $"{Config.BaseUrl.TrimEnd('/')}/models");
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await client.SendAsync(message, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var models = doc.RootElement.GetProperty("data").EnumerateArray()
                .Select(m => m.GetProperty("id").GetString() ?? "")
                .Select(id => id.StartsWith("models/") ? id[7..] : id)
                .Where(id => id.Length > 0 && IsChatModel(id)).Distinct()
                .OrderByDescending(id => id, StringComparer.OrdinalIgnoreCase).ToList();
            _models = (key, DateTime.UtcNow.AddMinutes(30), models);
            return models;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return _models?.Models ?? [];
        }
    }

    private const string NoCredit = "o projeto dessa chave está com faturamento ligado e sem créditos, e aí o Google para tudo, até o que é grátis. Crie a chave em um projeto novo, sem faturamento.";

    public async Task<string?> TryModelAsync(string model, CancellationToken ct = default, string? candidateKey = null)
    {
        if ((candidateKey ?? ApiKey) is not { Length: > 0 } key) return "falta a chave.";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var client = _http.CreateClient("llm");
            // Com uma ferramenta de mentira: modelo que não aceita ferramentas não serve para ela.
            using var schema = JsonDocument.Parse("""{"type":"object","properties":{}}""");
            var probe = new ChatRequest("Responda em português.", [AgentMessage.User("Diga apenas: ok")],
                [new ToolSpec("nenhuma", "Não use.", schema.RootElement.Clone())], MaxTokens: 50);
            using var response = await SendAsync(client, probe, model, key, timeout.Token);
            _blocked.TryRemove(model, out _);
            return null;
        }
        catch (HttpRequestException ex)
        {
            RememberRefusal(model, key, ex);
            return (int?)ex.StatusCode switch
            {
                429 => ex.Data[QuotaField] switch
                {
                    Quota.None => "ele não tem cota gratuita.",
                    Quota.NoCredit => NoCredit,
                    Quota.Day => "a cota gratuita dele acabou por hoje.",
                    _ => "o limite de pedidos por minuto foi atingido; tente daqui a pouco.",
                },
                402 => NoCredit,
                // As chaves novas do Google ("AQ.") levam até um minuto para valer, e até lá dão os mesmos erros de uma errada.
                400 when ex.Message.Contains("API key", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("Auth key", StringComparison.OrdinalIgnoreCase) => "a chave não é válida. Se acabou de criar, espere um minuto e tente de novo. Se não, copie de novo, inteira.",
                404 => "não está disponível para esta chave.",
                401 or 403 => "a chave não tem acesso a ele. Se acabou de criar, espere um minuto e tente de novo.",
                >= 500 => "está sobrecarregado agora; tente daqui a pouco.",
                { } code => $"o serviço recusou o pedido (erro {code}).",
                null => "sem conexão com o serviço.",
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "demorou mais de 15 segundos."; }
    }

    public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var key = ApiKey;
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"Chave do {DisplayName} não configurada.");

        using var client = _http.CreateClient("llm");
        using var response = await ConnectAsync(client, request, key, ct);

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        var partial = new SortedDictionary<int, (string Id, string Name, StringBuilder Args, string? Extra)>();
        int promptTokens = 0, completionTokens = 0;
        var thoughts = new ThoughtFilter();
        var author = response.RequestMessage is { } sent && sent.Options.TryGetValue(ModelOption, out var m) ? m : Config.Model;

        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("data:")) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            if (data.Length == 0) continue;

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                promptTokens = usage.TryGetProperty("prompt_tokens", out var p) ? p.GetInt32() : promptTokens;
                completionTokens = usage.TryGetProperty("completion_tokens", out var c) ? c.GetInt32() : completionTokens;
            }
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;

            var delta = choices[0].GetProperty("delta");
            if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && content.GetString() is { Length: > 0 } text && thoughts.Push(text) is { Length: > 0 } said)
                yield return new TextDelta(said);

            if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in tcs.EnumerateArray())
                {
                    var index = tc.TryGetProperty("index", out var i) ? i.GetInt32() : partial.Count;
                    if (!partial.TryGetValue(index, out var entry))
                        entry = ("", "", new StringBuilder(), null);
                    if (tc.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } idStr) entry.Id = idStr;
                    if (tc.TryGetProperty("extra_content", out var extra) && extra.ValueKind == JsonValueKind.Object) 
                    {
                        var node = JsonNode.Parse(extra.GetRawText())!.AsObject();
                        node[AuthorField] = author;
                        entry.Extra = node.ToJsonString();
                    }
                    if (tc.TryGetProperty("function", out var fn))
                    {
                        if (fn.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name) entry.Name = name;
                        if (fn.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.String) entry.Args.Append(a.GetString());
                    }
                    partial[index] = entry;
                }
            }
        }

        if (thoughts.Flush() is { Length: > 0 } rest) yield return new TextDelta(rest);
        if (partial.Count > 0)
        {
            yield return new ToolCallsRequested(partial.Values
                .Where(p => p.Name.Length > 0)
                .Select(p => new ToolCall(p.Id.Length > 0 ? p.Id : $"call_{Guid.NewGuid():N}"[..20], p.Name, p.Args.Length > 0 ? p.Args.ToString() : "{}", p.Extra))
                .ToList());
        }
        yield return new ChatCompleted(promptTokens, completionTokens, author);
    }

    /// <summary>
    /// Abre a resposta com o modelo escolhido. Se ele não começar em <see cref="HedgeDelay"/>, ou falhar por sobrecarga
    /// (503) ou cota (429), dispara também o reserva seguinte e fica com quem responder primeiro: numa conversa, um pico
    /// de 10 s no servidor é pior do que um modelo um pouco menor. Quem falhou vai para o fim da fila por um minuto.
    /// </summary>
    private async Task<HttpResponseMessage> ConnectAsync(HttpClient client, ChatRequest request, string key, CancellationToken ct)
    {
        // Cada modelo tem o seu limite: quando o escolhido enche o minuto, o outro atende.
        var tokens = MinuteBudget.Estimate(BuildBody(request, Config.Model).ToJsonString().Length);
        var waiting = new Queue<string>(BackupModels.Prepend(Config.Model).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => _avoidUntil.TryGetValue(m, out var until) && until > DateTime.UtcNow ? 2 : Fits(m, tokens) ? 0 : 1));
        var running = new Dictionary<Task<HttpResponseMessage>, (string Model, CancellationTokenSource Cts)>();
        Exception? first = null;

        void Launch()
        {
            var model = waiting.Dequeue();
            _budget.Spend(model, tokens);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20)); // só até a resposta começar; o corpo em streaming não tem limite
            running.Add(SendAsync(client, request, model, key, cts.Token), (model, cts));
        }

        try
        {
            Launch();
            while (running.Count > 0)
            {
                var any = Task.WhenAny(running.Keys);
                if (waiting.Count > 0 && running.Count < 3 && Fits(waiting.Peek(), tokens) && await Task.WhenAny(any, Task.Delay(PatienceFor(Config.Model), ct)) != any)
                {
                    ct.ThrowIfCancellationRequested();
                    Launch();
                    continue;
                }
                var done = await any;
                var (model, cts) = running[done];
                running.Remove(done);
                try
                {
                    var response = await done;
                    cts.CancelAfter(Timeout.InfiniteTimeSpan);
                    _blocked.TryRemove(model, out _);
                    return response;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    cts.Dispose();
                    if (ex is OperationCanceledException)
                        ex = new HttpRequestException($"{DisplayName} ({model}) demorou demais para responder.", ex, System.Net.HttpStatusCode.GatewayTimeout);
                    // Chave recusada ou pedido inválido: trocar de modelo não resolve.
                    if (ex is HttpRequestException { StatusCode: { } code } && (int)code is not (404 or 408 or 429 or >= 500)) throw ex;
                    // Todos no limite: vale o que abre primeiro.
                    if (first == null || ex.Data[ChatFailure.RetryAfter] is TimeSpan sooner && first.Data[ChatFailure.RetryAfter] is TimeSpan later && sooner < later) first = ex;
                    RememberRefusal(model, key, ex);
                    _avoidUntil[model] = DateTime.UtcNow + (ex.Data[ChatFailure.RetryAfter] is TimeSpan pause ? pause : TimeSpan.FromMinutes(ex.Data[QuotaField] is Quota.None or Quota.Day ? 60 : 1));
                    if (running.Count == 0 && waiting.Count > 0) Launch();
                }
            }
            throw first!;
        }
        finally
        {
            foreach (var (task, (_, cts)) in running)
            {
                cts.Cancel();
                _ = task.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, ChatRequest request, string model, string key, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{Config.BaseUrl.TrimEnd('/')}/chat/completions")
        {
            Content = new StringContent(BuildBody(request, model).ToJsonString(), Encoding.UTF8, "application/json")
        };
        message.Options.Set(ModelOption, model);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            var err = await response.Content.ReadAsStringAsync(ct);
            var error = new HttpRequestException($"{DisplayName} ({model}) {(int)response.StatusCode}: {Truncate(err)}", null, response.StatusCode);
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests) error.Data[QuotaField] = QuotaOf(err);
            if (error.Data[QuotaField] is Quota.Minute && RetryAfter(err) is { } pause) error.Data[ChatFailure.RetryAfter] = pause;
            throw error;
        }
    }

    private JsonObject BuildBody(ChatRequest request, string model)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = BuildMessages(request, model),
            ["stream"] = true,
            [MaxTokensField] = request.MaxTokens,
        };
        if (SupportsTemperature(model)) body["temperature"] = request.Temperature;
        if (SupportsStreamUsage) body["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (ReasoningEffort(model) is { } effort) body["reasoning_effort"] = effort;
        if (request.Tools.Count > 0) body["tools"] = BuildTools(request.Tools);
        return body;
    }

    private JsonArray BuildMessages(ChatRequest request, string model)
    {
        var arr = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt } };
        foreach (var m in request.Messages)
        {
            switch (m.Role)
            {
                case Roles.Tool:
                    arr.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["content"] = m.Content });
                    break;
                case Roles.Assistant when m.ToolCalls is { Count: > 0 }:
                    arr.Add(new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = m.Content.Length > 0 ? m.Content : null,
                        ["tool_calls"] = new JsonArray(m.ToolCalls.Select((c, i) =>
                        {
                            var call = new JsonObject
                            {
                                ["id"] = c.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.ArgumentsJson },
                            };
                            if (ToolCallExtra(c, i == 0, model) is { } extra) call["extra_content"] = extra;
                            return (JsonNode)call;
                        }).ToArray()),
                    });
                    break;
                default:
                    arr.Add(new JsonObject { ["role"] = m.Role, ["content"] = m.Content });
                    break;
            }
        }
        return arr;
    }

    private static JsonArray BuildTools(IReadOnlyList<ToolSpec> tools) =>
        new(tools.Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["parameters"] = JsonNode.Parse(t.ParametersSchema.GetRawText()),
            }
        }).ToArray());

    /// <summary>Modelos de raciocínio da OpenAI (o1, o3, o4, gpt-5...) só aceitam a temperatura padrão.</summary>
    protected virtual bool SupportsTemperature(string model)
    {
        var m = model.ToLowerInvariant();
        return !(m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4") || m.StartsWith("gpt-5"));
    }

    private static string Truncate(string s) => s.Length > 300 ? s[..300] : s;
}

/// <summary>Groq: modelos abertos com resposta muito rápida e plano gratuito (sem cartão).</summary>
public sealed class GroqEngine : OpenAiCompatibleEngine
{
    public GroqEngine(IHttpClientFactory http, ISettingsStore settings) : base(http, settings) { }
    public override string Id => "groq";
    public override string DisplayName => "Groq (grátis)";
    protected override CloudEngineSettings Config => Settings.Current.Groq;
    protected override string? EnvironmentApiKey => Environment.GetEnvironmentVariable("GROQ_API_KEY");
    protected override string MaxTokensField => "max_completion_tokens";
    protected override string? ReasoningEffort(string model) => model.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase) ? "low" : null;
}

public sealed class OpenAiEngine : OpenAiCompatibleEngine
{
    public OpenAiEngine(IHttpClientFactory http, ISettingsStore settings) : base(http, settings) { }
    public override string Id => "openai";
    public override string DisplayName => "ChatGPT (OpenAI)";
    protected override CloudEngineSettings Config => Settings.Current.OpenAI;
    protected override string? EnvironmentApiKey => Environment.GetEnvironmentVariable("OPENAI_API_KEY");
    protected override string MaxTokensField => "max_completion_tokens";
}

public sealed class GeminiEngine : OpenAiCompatibleEngine
{
    /// <summary>
    /// Os Gemma que o Google hospeda, do mais leve para o maior. São os únicos sem plano pago: não há como virarem cobrança.
    /// </summary>
    public static readonly IReadOnlyList<string> FreeGemma = ["gemma-4-26b-a4b-it", "gemma-4-31b-it"];
    private static bool IsGemma(string model) => model.StartsWith("gemma", StringComparison.OrdinalIgnoreCase);

    public GeminiEngine(IHttpClientFactory http, ISettingsStore settings) : base(http, settings) { }
    public override bool MayStudyContent => true;
    public override string Id => "gemini";
    public override string DisplayName => IsGemma(Config.Model) ? "Gemma (Google)" : "Gemini (Google)";
    protected override CloudEngineSettings Config => Settings.Current.Gemini;
    protected override string? EnvironmentApiKey =>
        Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");
    protected override bool SupportsStreamUsage => false;
    // Com o Gemma escolhido, a reserva é só o outro Gemma: um Gemini poderia ser cobrado se o projeto tiver faturamento.
    protected override IReadOnlyList<string> BackupModels => IsGemma(Config.Model) ? FreeGemma : ["gemini-3.1-flash-lite", "gemini-3.5-flash-lite", "gemini-3.6-flash"];
    protected override string? ReasoningEffort(string model) => IsGemma(model) ? "minimal" /* desligado; "low" e "none" ele recusa */ : !model.StartsWith("gemini-3", StringComparison.OrdinalIgnoreCase) ? null
        : model.Contains("lite", StringComparison.OrdinalIgnoreCase) ? "minimal" : "low" /* os maiores recusam "minimal" (erro 400) */;

    /// <summary>
    /// O Gemini 3 recusa o histórico se a chamada de ferramenta voltar sem a assinatura de raciocínio dele.
    /// Para chamadas feitas por outro cérebro, o Google define um valor que dispensa a validação.
    /// </summary>
    protected override JsonNode? ToolCallExtra(ToolCall call, bool firstInMessage, string model)
    {
        if (call.ExtraJson != null && JsonNode.Parse(call.ExtraJson) is JsonObject extra)
        {
            // A assinatura só vale para o modelo que a criou (o reserva pode ter respondido a rodada anterior).
            var author = (string?)extra[AuthorField];
            extra.Remove(AuthorField);
            if (author == null || author == model) return extra;
        }
        return firstInMessage && !IsGemma(model)
            ? new JsonObject { ["google"] = new JsonObject { ["thought_signature"] = "skip_thought_signature_validator" } }
            : null;
    }
    protected override bool SupportsTemperature(string model) => true;
    protected override int? TokensPerMinute(string model) => IsGemma(model) ? 16000 : null; // a cota que o próprio Google informa no erro 429
    protected override TimeSpan PatienceFor(string model) =>
        model.Contains("flash", StringComparison.OrdinalIgnoreCase) ? HedgeDelay : IsGemma(model) ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(8);

    protected override bool IsChatModel(string model) => ChatModel.IsMatch(model) && !OtherPurpose.IsMatch(model);
    private static readonly System.Text.RegularExpressions.Regex ChatModel = new(@"^(gemini|gemma)-\d", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex OtherPurpose =
        new(@"image|tts|audio|live|embed|robotics|computer|transcri|video|omni|search|translate|customtools|-\d{3}$", System.Text.RegularExpressions.RegexOptions.Compiled);
}
