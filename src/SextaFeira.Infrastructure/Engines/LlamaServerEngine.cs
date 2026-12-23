using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>Velocidade medida pelo próprio motor na última resposta.</summary>
public sealed record EngineSpeed(int ReadTokens, double ReadPerSecond, int WrittenTokens, double WrittenPerSecond);

/// <summary>Onde o motor guarda o que já leu. Outra versão do motor não entende o arquivo: por isso a etiqueta.</summary>
public sealed record Readings(string Folder, string Version);

/// <summary>
/// O llama.cpp direto, sem o Ollama: é o motor do aplicativo Android, que roda como um processo dentro dele.
/// No computador, serve para testar o mesmo cérebro antes de ir para o celular.
/// </summary>
public sealed class LlamaServerEngine(IHttpClientFactory http, string model, string baseUrl, string? apiKey = null, Readings? readings = null) : IChatEngine
{
    public string Id => "llama";
    public string DisplayName => "llama.cpp (neste aparelho)";
    public bool IsLocal => true;
    public string CurrentModel => model;
    /// <summary>Cada pedido ao modelo; uma resposta com ferramenta faz mais de um.</summary>
    public event Action<EngineSpeed>? Measured;

    public async Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) =>
        await IsLoadedAsync(ct) ? new(true, $"Modelo {model} pronto.", [model]) : new(false, "O modelo ainda está carregando.");

    public async Task<bool> IsLoadedAsync(CancellationToken ct = default)
    {
        try
        {
            using var client = http.CreateClient("probe");
            using var response = await client.GetAsync($"{baseUrl}/health", ct); // 503 enquanto carrega
            return response.IsSuccessStatusCode;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var client = http.CreateClient("llm");
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v1/chat/completions")
        {
            Content = new StringContent(Body(request, model).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (apiKey != null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"llama.cpp {(int)response.StatusCode}: {(error.Length > 200 ? error[..200] : error)}", null, response.StatusCode);
        }

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var guard = new WrittenJsonGuard(request.Tools);
        EngineSpeed? speed = null;
        var partial = new SortedDictionary<int, (string Id, string Name, StringBuilder Args)>();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("error:")) throw new HttpRequestException($"llama.cpp: {line[6..].Trim()}");
            if (!line.StartsWith("data:")) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var e)) throw new HttpRequestException($"llama.cpp: {e.GetRawText()}");
            if (root.TryGetProperty("timings", out var t)) speed = Speed(t);
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
            if (!choices[0].TryGetProperty("delta", out var delta)) continue;

            if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && content.GetString() is { Length: > 0 } text
                && guard.Feed(text) is { } clean) yield return new TextDelta(clean);

            if (!delta.TryGetProperty("tool_calls", out var calls) || calls.ValueKind != JsonValueKind.Array) continue;
            foreach (var call in calls.EnumerateArray())
            {
                var index = call.TryGetProperty("index", out var i) ? i.GetInt32() : partial.Count;
                var (id, name, args) = partial.GetValueOrDefault(index, ("", "", new StringBuilder()));
                if (call.TryGetProperty("id", out var d) && d.GetString() is { Length: > 0 } newId) id = newId;
                if (call.TryGetProperty("function", out var fn))
                {
                    if (fn.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } newName) name = newName;
                    if (fn.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.String) args.Append(a.GetString());
                }
                partial[index] = (id, name, args);
            }
        }

        if (speed != null) Measured?.Invoke(speed);
        var found = partial.Values.Where(p => p.Name.Length > 0)
            .Select(p => new ToolCall(p.Id.Length > 0 ? p.Id : $"call_{Guid.NewGuid():N}"[..20], p.Name, p.Args.Length > 0 ? p.Args.ToString() : "{}")).ToList();
        if (found.Count == 0)
        {
            var rest = guard.Finish(out var written);
            if (written != null) found.Add(written);
            if (rest != null) yield return new TextDelta(rest);
        }
        if (found.Count > 0) yield return new ToolCallsRequested(found);
        yield return new ChatCompleted(speed?.ReadTokens ?? 0, speed?.WrittenTokens ?? 0);
    }

    private const int KeptReadings = 3; // por modo; cada uma tem uns 45 MB

    /// <summary>
    /// Ler as instruções e as ferramentas leva perto de meio minuto. Lê uma vez, guarda o estado no disco e, nas próximas
    /// aberturas, só o carrega: centésimos de segundo. O arquivo tem só o começo fixo, nada da conversa.
    /// </summary>
    public async Task<bool> AnchorAsync(ChatRequest request, CancellationToken ct = default)
    {
        if (readings == null) return false;
        try
        {
            var body = Body(request, model);
            var slot = body["id_slot"]!.GetValue<int>();
            var start = await StartOfAsync(body, ct);
            if (start.Length < 200) return false;
            var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{model}\n{readings.Version}\n{start}")))[..24];
            var file = new FileInfo(Path.Combine(readings.Folder, $"{slot}-{key}.bin"));
            if (file.Exists)
            {
                try
                {
                    await PostAsync($"/slots/{slot}?action=restore", new JsonObject { ["filename"] = file.Name }, ct);
                    file.LastWriteTimeUtc = DateTime.UtcNow; // a usada por último é a última a sair
                    return true;
                }
                catch (HttpRequestException) { file.Delete(); } // incompleto ou de outra versão: lê de novo
            }
            var read = await PostAsync("/completion", new JsonObject { ["prompt"] = start, ["n_predict"] = 0, ["id_slot"] = slot, ["cache_prompt"] = true }, ct);
            if (read.TryGetProperty("timings", out var t)) Measured?.Invoke(Speed(t));
            foreach (var old in new DirectoryInfo(readings.Folder).GetFiles($"{slot}-*.bin").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptReadings - 1)) old.Delete();
            await PostAsync($"/slots/{slot}?action=save", new JsonObject { ["filename"] = file.Name }, ct);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    /// <summary>O texto que o modelo lê antes da fala da pessoa: o que há em comum entre dois pedidos que só diferem nela.</summary>
    private async Task<string> StartOfAsync(JsonObject body, CancellationToken ct)
    {
        async Task<string> With(string said)
        {
            var copy = (JsonObject)body.DeepClone();
            copy["messages"]!.AsArray()[^1]!["content"] = said;
            return (await PostAsync("/apply-template", copy, ct)).GetProperty("prompt").GetString()!;
        }
        var (a, b) = (await With("0"), await With("x"));
        var same = a.AsSpan().CommonPrefixLength(b);
        // Termina numa marca do modelo ("<|im_start|>"): cortar no meio de uma palavra mudaria a divisão dela.
        return a[..(a.LastIndexOf('>', Math.Max(0, same - 1)) + 1)];
    }

    private async Task<JsonElement> PostAsync(string path, JsonObject body, CancellationToken ct)
    {
        using var client = http.CreateClient("llm");
        using var message = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (apiKey != null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await client.SendAsync(message, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.Clone();
    }

    private static EngineSpeed Speed(JsonElement t)
    {
        double Get(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        return new((int)Get("prompt_n"), Get("prompt_per_second"), (int)Get("predicted_n"), Get("predicted_per_second"));
    }

    internal static JsonObject Body(ChatRequest request, string model)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt } };
        foreach (var m in request.Messages)
        {
            var o = new JsonObject { ["role"] = m.Role, ["content"] = m.Content };
            if (m.ToolCalls is { Count: > 0 })
                o["tool_calls"] = new JsonArray(m.ToolCalls.Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = c.Id, ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = string.IsNullOrWhiteSpace(c.ArgumentsJson) ? "{}" : c.ArgumentsJson },
                }).ToArray());
            if (m.Role == Roles.Tool) (o["name"], o["tool_call_id"]) = (m.ToolName, m.ToolCallId);
            messages.Add(o);
        }
        var body = new JsonObject
        {
            ["messages"] = messages, ["stream"] = true, ["temperature"] = request.Temperature, ["max_tokens"] = request.MaxTokens,
            ["stop"] = new JsonArray("<nota", "</nota"),
            ["cache_prompt"] = true,
            // Papo e tarefa têm instruções diferentes. Cada um no seu espaço, um não apaga o que o outro já leu.
            ["id_slot"] = request.Casual ? 0 : 1,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
        };
        if (ModelProfile.For(model).Compact) (body["top_k"], body["top_p"], body["repeat_penalty"]) = (50, 1.0, 1.1); // recomendação da Liquid
        if (request.Tools.Count > 0) body["tools"] = OllamaEngine.BuildTools(request.Tools);
        return body;
    }
}
