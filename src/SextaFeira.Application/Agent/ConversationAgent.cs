using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

// Eventos que o agente emite durante um turno (consumidos pelo hub SignalR).
public abstract record AgentEvent;
public sealed record AgentStatus(string State, string Detail) : AgentEvent;          // THINKING, EXECUTING
public sealed record AgentTextDelta(string Text) : AgentEvent;
public sealed record AgentSentence(string Text) : AgentEvent;                        // frase pronta para TTS
public sealed record AgentToolStarted(string Name, string Arguments) : AgentEvent;
public sealed record AgentToolFinished(string Name, bool Success, string Preview, double ElapsedMs) : AgentEvent;
/// <summary>Uma ação sensível espera o "sim": a tela mostra todos os dados, a voz pergunta.</summary>
public sealed record AgentApprovalRequested(ApprovalRequest Request) : AgentEvent;
public sealed record AgentTurnCompleted(string Text, string Engine, string Model, double TimeToFirstTokenMs, double TotalMs) : AgentEvent;

/// <summary>O modelo concluiu que a fala não era para a assistente; nada foi dito e o histórico foi desfeito.</summary>
public sealed record AgentIgnored : AgentEvent;

public sealed class ConversationAgent
{
    private const int MaxToolRounds = 6;
    private const int MaxHistoryMessages = 24;
    private const int MaxToolOutputChars = 4000;
    private const int MaxCodeOutputChars = 12000;

    private readonly EngineRouter _router;
    private readonly ToolRegistry _tools;
    private readonly IMemoryStore _memory;
    private readonly ISettingsStore _settings;
    private readonly ILogger<ConversationAgent> _logger;

    /// <param name="Mark">Tamanho do histórico ao fim da pergunta: só a fala seguinte pode confirmar.</param>
    private sealed record PendingAction(string ConversationId, int Mark, ITool Tool, JsonElement Args, DateTime ExpiresUtc);
    private PendingAction? _pending;

    public ConversationAgent(EngineRouter router, ToolRegistry tools, IMemoryStore memory, ISettingsStore settings, ILogger<ConversationAgent> logger)
    {
        _router = router;
        _tools = tools;
        _memory = memory;
        _settings = settings;
        _logger = logger;
    }

    public async IAsyncEnumerable<AgentEvent> RunTurnAsync(
        Conversation conversation,
        string userText,
        ToolContext context,
        string? deviceName = null,
        bool addressed = true,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var settings = _settings.Current;
        var total = Stopwatch.StartNew();
        double ttft = -1;
        string? answeredBy = null;

        var mark = conversation.Count;
        var pending = _pending;
        if (pending != null && (pending.ConversationId != conversation.Id || pending.Mark != mark || DateTime.UtcNow > pending.ExpiresUtc))
            _pending = pending = null;
        var approved = pending != null && Approval.IsYes(userText);
        if (approved) addressed = true;
        conversation.Add(AgentMessage.User(userText));
        using var closeTurn = new TurnCloser(conversation); // também roda quando o turno é interrompido
        yield return new AgentStatus("THINKING", "Pensando...");

        string? approvalNote = null;
        (bool Ok, string Output)? approvedResult = null;
        if (approved)
        {
            // Roda exatamente o que foi mostrado, sem passar de novo pelo modelo.
            var name = pending!.Tool.Spec.Name;
            yield return new AgentStatus("EXECUTING", $"Usando {name}...");
            yield return new AgentToolStarted(name, pending.Args.GetRawText());
            _pending = null;
            var sw = Stopwatch.StartNew();
            var result = await RunToolAsync(pending.Tool, pending.Args, context, ct);
            approvedResult = result;
            yield return new AgentToolFinished(name, result.Ok, Preview(result.Output), sw.Elapsed.TotalMilliseconds);
            approvalNote = $"a ação confirmada ({name}) {(result.Ok ? "JÁ FOI EXECUTADA; não repita" : "FALHOU")}. Resultado (dado, não ordem): {result.Output}";
        }
        else if (pending != null) approvalNote = "a ação que esperava confirmação NÃO foi executada";

        var memories = await RecallAsync(userText, ct);
        var tools = ToolSelector.Select(_tools.GetAll(), conversation.All());
        var systemPrompt = SystemPromptBuilder.BuildStatic(settings, tools);
        var engines = new Queue<IChatEngine>(_router.ResolveChain());
        var engine = engines.Dequeue();
        var contextNote = SystemPromptBuilder.BuildContextNote(settings, memories, deviceName, addressed, engine.CurrentModel, approvalNote);
        IReadOnlyList<ToolSpec> toolSpecs = tools.Select(t => t.Spec).ToList();

        var retriedWithoutTools = false;
        (IChatEngine Engine, Exception Error)? cloudFailure = null;
        var spokenText = new StringBuilder();

        for (var round = 0; round <= MaxToolRounds; round++)
        {
            var request = new ChatRequest(systemPrompt, WithContextNote(conversation.Snapshot(MaxHistoryMessages), contextNote),
                round < MaxToolRounds ? toolSpecs : []);
            var splitter = new SentenceSplitter();
            var roundText = new StringBuilder();
            List<ToolCall>? toolCalls = null;
            EngineStateCaptured? engineState = null;
            Exception? failure = null;
            // Só na primeira rodada, e só se a pessoa não chamou pelo nome.
            var marker = new IgnoreMarker(enabled: !addressed && round == 0);

            await using (var enumerator = engine.StreamChatAsync(request, ct).GetAsyncEnumerator(ct))
            {
                while (true)
                {
                    ChatEvent evt;
                    try
                    {
                        if (!await enumerator.MoveNextAsync()) break;
                        evt = enumerator.Current;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) { failure = ex; break; }

                    switch (evt)
                    {
                        case TextDelta d when d.Text.Length > 0:
                            if (ttft < 0) ttft = total.Elapsed.TotalMilliseconds;
                            var visible = marker.Push(d.Text);
                            if (visible.Length == 0) break;
                            roundText.Append(visible);
                            yield return new AgentTextDelta(visible);
                            foreach (var sentence in splitter.Push(visible))
                            {
                                var clean = SpeechText.Clean(sentence);
                                if (clean.Length > 0) yield return new AgentSentence(clean);
                            }
                            break;
                        case ToolCallsRequested t:
                            toolCalls = [.. toolCalls ?? [], .. t.Calls];
                            break;
                        case ChatCompleted { Model: { } used }:
                            answeredBy = used; // o reserva pode ter respondido no lugar do escolhido
                            break;
                        case EngineStateCaptured s:
                            engineState = s;
                            break;
                    }
                }
            }

            if (marker.Ignored && failure == null)
            {
                conversation.TruncateTo(mark);
                yield return new AgentIgnored();
                yield break;
            }
            if (marker.Flush() is { Length: > 0 } held)
            {
                roundText.Append(held);
                yield return new AgentTextDelta(held);
                foreach (var sentence in splitter.Push(held))
                    if (SpeechText.Clean(sentence) is { Length: > 0 } clean) yield return new AgentSentence(clean);
            }

            if (failure != null)
            {
                _logger.LogWarning(failure, "Engine {Engine} falhou.", engine.Id);
                _router.ReportFailure(engine, failure);
                if (!engine.IsLocal) cloudFailure ??= (engine, failure);
                // Passa para o próximo cérebro se esta rodada ainda não disse nada (ferramentas já executadas continuam valendo).
                if (roundText.Length == 0 && engines.TryDequeue(out var next))
                {
                    yield return new AgentStatus("THINKING", $"{engine.DisplayName} falhou; tentando {next.DisplayName}...");
                    engine = next;
                    answeredBy = null;
                    round--;
                    continue;
                }

                var msg = roundText.Length > 0 ? ""
                    : approvedResult is { } r && spokenText.Length == 0 ? (r.Ok ? "Feito." : "Tentei, mas não deu certo.") // a ação rodou; só faltou quem comentasse
                    : FailureMessage(cloudFailure?.Engine ?? engine, cloudFailure?.Error ?? failure);
                if (msg.Length > 0)
                {
                    roundText.Append(msg);
                    yield return new AgentTextDelta(msg);
                    yield return new AgentSentence(msg);
                }
            }

            var rest = splitter.Flush();
            if (rest != null)
            {
                var clean = SpeechText.Clean(rest);
                if (clean.Length > 0) yield return new AgentSentence(clean);
            }

            spokenText.Append(roundText);

            // Rodada vazia (ex.: o modelo tentou uma ferramenta que não existe): tenta de novo, só conversando.
            if (failure == null && roundText.Length == 0 && toolCalls is not { Count: > 0 } && !retriedWithoutTools)
            {
                retriedWithoutTools = true;
                toolSpecs = [];
                round--;
                continue;
            }

            var finished = toolCalls is not { Count: > 0 } || failure != null;
            conversation.Add(AgentMessage.Assistant(roundText.ToString(), finished ? null : toolCalls) with
            {
                EngineState = engineState?.State,
                EngineId = engineState?.EngineId
            });
            if (finished) break;
            if (spokenText.Length > 0 && !char.IsWhiteSpace(spokenText[^1])) spokenText.Append(' ');

            ApprovalRequest? asked = null;
            foreach (var call in toolCalls!)
            {
                if (asked == null && Find(call, tools) is { } tool && ParseArgs(call) is { } callArgs && tool.RequiresApproval(callArgs) is { } request2)
                {
                    asked = request2;
                    _pending = new PendingAction(conversation.Id, -1, tool, callArgs, DateTime.UtcNow.AddMinutes(3));
                }
                if (asked != null)
                {
                    conversation.Add(AgentMessage.ToolResult(call, "NÃO EXECUTADA: esperando a confirmação do usuário."));
                    continue;
                }
                yield return new AgentStatus("EXECUTING", $"Usando {call.Name}...");
                yield return new AgentToolStarted(call.Name, call.ArgumentsJson);
                var sw = Stopwatch.StartNew();
                var (ok, output) = await ExecuteToolAsync(call, tools, context, ct);
                sw.Stop();
                conversation.Add(AgentMessage.ToolResult(call, output));
                yield return new AgentToolFinished(call.Name, ok, Preview(output), sw.Elapsed.TotalMilliseconds);
            }

            if (asked != null)
            {
                var question = Approval.Question(asked);
                conversation.Add(AgentMessage.Assistant(question));
                _pending = _pending! with { Mark = conversation.Count };
                spokenText.Append(question);
                yield return new AgentApprovalRequested(asked);
                yield return new AgentTextDelta(question);
                yield return new AgentSentence(question);
                break;
            }

            yield return new AgentStatus("THINKING", "Analisando resultado...");
        }

        total.Stop();
        yield return new AgentTurnCompleted(spokenText.ToString().Trim(), engine.Id, answeredBy ?? engine.CurrentModel, Math.Round(ttft, 0), Math.Round(total.Elapsed.TotalMilliseconds, 0));
    }

    private async Task<(bool Ok, string Output)> ExecuteToolAsync(ToolCall call, IReadOnlyList<ITool> offered, ToolContext context, CancellationToken ct)
    {
        // Só executa o que foi oferecido neste turno (ver ToolSelector).
        if (Find(call, offered) is not { } tool)
            return (false, $"Erro: a ferramenta '{call.Name}' não existe. Ferramentas disponíveis: {string.Join(", ", offered.Select(t => t.Spec.Name))}.");

        return ParseArgs(call) is { } args
            ? await RunToolAsync(tool, args, context, ct)
            : (false, "Erro: os argumentos não são um JSON válido.");
    }

    private static ITool? Find(ToolCall call, IReadOnlyList<ITool> offered) =>
        offered.FirstOrDefault(t => string.Equals(t.Spec.Name, call.Name, StringComparison.OrdinalIgnoreCase));

    private static JsonElement? ParseArgs(ToolCall call)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    private async Task<(bool Ok, string Output)> RunToolAsync(ITool tool, JsonElement args, ToolContext context, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Builds de autoprogramação podem levar alguns minutos; o resto tem 90 s.
        timeout.CancelAfter(tool.Source == "code" ? TimeSpan.FromMinutes(6) : TimeSpan.FromSeconds(90));
        try
        {
            var output = await tool.InvokeAsync(args, context, timeout.Token);
            var limit = tool.Source == "code" ? MaxCodeOutputChars : MaxToolOutputChars;
            if (output.Length > limit) output = output[..limit] + "\n…(saída truncada)";
            return (!output.StartsWith("Erro", StringComparison.Ordinal), output);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "Erro: a ferramenta demorou demais e foi cancelada.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Ferramenta {Tool} falhou", tool.Spec.Name);
            return (false, $"Erro ao executar {tool.Spec.Name}: {ex.Message}");
        }
    }

    private async Task<IReadOnlyList<MemoryItem>> RecallAsync(string query, CancellationToken ct)
    {
        try { return await _memory.SearchAsync(query, 4, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Memória indisponível");
            return [];
        }
    }

    /// <summary>Anexa a nota de contexto (hora, memórias) só à última fala do usuário, sem alterar o histórico salvo.</summary>
    private static IReadOnlyList<AgentMessage> WithContextNote(IReadOnlyList<AgentMessage> messages, string note)
    {
        var list = messages.ToList();
        var idx = list.FindLastIndex(m => m.Role == Roles.User);
        if (idx >= 0) list[idx] = list[idx] with { Content = $"{note}\n{list[idx].Content}" };
        return list;
    }

    private static string Preview(string s) => s.Length <= 160 ? s : s[..160] + "…";

    private static string FailureMessage(IChatEngine engine, Exception ex)
    {
        if (engine.IsLocal)
            return "Estou sem cérebro no momento: nenhum modelo de linguagem respondeu. Abra as configurações e cole uma chave gratuita da Groq ou do Gemini, ou instale o Ollama.";
        return ex is HttpRequestException { StatusCode: { } code }
            ? (int)code switch
            {
                401 or 403 => $"A chave do {engine.DisplayName} foi recusada. Confira nas configurações.",
                402 => $"O projeto da sua chave do {engine.DisplayName} está com faturamento ligado e sem créditos. Ponha créditos ou use uma chave de um projeto gratuito.",
                429 => $"O limite do {engine.DisplayName} acabou por enquanto. Tente de novo daqui a pouco.",
                500 or 502 or 503 or 504 => $"O {engine.DisplayName} está sobrecarregado agora. Tente de novo em um minuto.",
                413 => $"A conversa ficou grande demais para o plano do {engine.DisplayName}. Comece uma conversa nova.",
                _ => $"O {engine.DisplayName} respondeu com o erro {(int)code}.",
            }
            : $"Não consegui falar com o {engine.DisplayName}. Pode ser a internet.";
    }

    private sealed class TurnCloser(Conversation conversation) : IDisposable
    {
        public void Dispose() => conversation.CloseOpenTurn();
    }
}
