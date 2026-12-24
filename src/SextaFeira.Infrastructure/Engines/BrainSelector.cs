using System.Text.RegularExpressions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.Infrastructure.Engines;

public sealed record BrainInfo(string Engine, string DisplayName, string Model, IReadOnlyList<string> Models,
    IReadOnlyDictionary<string, string> Unavailable);

/// <summary>
/// Troca o cérebro e o modelo, pela tela ou por voz. Só troca depois que o modelo novo responde a um pedido de teste:
/// um modelo sem cota grátis ou inexistente deixaria a assistente muda, sem como pedir por voz para voltar.
/// </summary>
public sealed class BrainSelector(EngineRouter router, ISettingsStore settings)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<BrainInfo> DescribeAsync(string? engineId = null, CancellationToken ct = default)
    {
        var engine = Find(engineId);
        return new(engine.Id, engine.DisplayName, engine.CurrentModel, await engine.ListModelsAsync(ct), engine.UnavailableModels);
    }

    public async Task<(bool Ok, string Message)> SwitchAsync(string? engineId, string? requested, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (engineId == EngineRouter.Auto && string.IsNullOrWhiteSpace(requested))
            {
                await SaveAsync(s => s.ActiveEngine = EngineRouter.Auto, ct);
                return (true, "Modo automático ligado: uso os serviços gratuitos disponíveis.");
            }

            var engine = Find(engineId);
            var model = engine.CurrentModel;
            if (!string.IsNullOrWhiteSpace(requested))
            {
                var available = await engine.ListModelsAsync(ct);
                if (available.Count == 0) return (false, $"não consegui obter a lista de modelos do {engine.DisplayName}");
                var matches = Match(requested, available);
                if (matches.Count != 1)
                    return (false, (matches.Count == 0 ? $"não existe modelo \"{requested}\"" : $"\"{requested}\" serve para mais de um modelo")
                                   + $". Opções: {string.Join(", ", matches.Count == 0 ? available : matches)}");
                model = matches[0];
            }

            if (await engine.TryModelAsync(model, ct) is { } error) return (false, $"o {model} não respondeu ao teste, então continuo como estava. Motivo: {error}");
            await SaveAsync(s =>
            {
                // No automático, trocar o modelo de um serviço não desliga a troca automática entre serviços.
                if (engineId is not (null or "" or EngineRouter.Auto)) s.ActiveEngine = engine.Id;
                switch (engine.Id)
                {
                    case "ollama": s.Ollama.Model = model; break;
                    case "groq": s.Groq.Model = model; break;
                    case "gemini": s.Gemini.Model = model; break;
                    case "openai": s.OpenAI.Model = model; break;
                    case "anthropic": s.Anthropic.Model = model; break;
                }
            }, ct);
            return (true, $"Agora uso o {model} ({engine.DisplayName}).");
        }
        catch (ArgumentException ex) { return (false, ex.Message); }
        finally { _lock.Release(); }
    }

    /// <summary>Guarda a chave do Google só depois que o Gemma responde com ela, e passa a usá-lo. O modelo local fica de reserva.</summary>
    public async Task<(bool Ok, string Message)> ConnectGemmaAsync(string? key, CancellationToken ct = default)
    {
        key = key?.Trim() ?? "";
        if (key.Length is < 20 or > 200 || key.Any(c => char.IsWhiteSpace(c) || c > 126)) return (false, "Isso não parece uma chave. Copie de novo, inteira.");
        await _lock.WaitAsync(ct);
        try
        {
            var engine = Find("gemini");
            string? first = null;
            foreach (var model in GeminiEngine.FreeGemma)
            {
                if (await engine.TryModelAsync(model, ct, key) is { } error) { first ??= error; continue; }
                await SaveAsync(s => { (s.Gemini.ApiKey, s.Gemini.Model, s.ActiveEngine, s.FallbackToLocal) = (key, model, EngineRouter.Auto, true); }, ct);
                return (true, "Pronto. Agora eu penso com o Gemma, do Google.");
            }
            return (false, $"Não guardei a chave: {first}");
        }
        finally { _lock.Release(); }
    }

    public ITool CreateTool() => new FunctionTool("builtin", "switch_brain",
        "Mostra ou troca o modelo de IA (cérebro) que você usa. Sem parâmetros: diz o atual e as opções. Use quando pedirem para trocar de modelo, de Gemini ou para o modelo local.",
        """{"type":"object","properties":{"model":{"type":"string","description":"modelo pedido, ex.: 3.1 flash lite"},"engine":{"type":"string","enum":["gemini","groq","ollama","auto"],"description":"só se pedirem outro serviço (ollama = modelo local)"}}}""",
        async (a, _, ct) =>
        {
            var (engine, model) = (a.Str("engine"), a.Str("model"));
            if (string.IsNullOrWhiteSpace(engine) && string.IsNullOrWhiteSpace(model))
            {
                var b = await DescribeAsync(null, ct);
                return $"Em uso: {b.Model} ({b.DisplayName}). Disponíveis: {string.Join(", ", b.Models.Where(m => !b.Unavailable.ContainsKey(m)))}. Ao falar, cite só os principais.";
            }
            // Conferido aqui e não só no esquema: o modelo de IA pode mandar qualquer coisa, e estes serviços cobram.
            if (engine is "openai" or "anthropic") return "Erro: serviço pago só pode ser escolhido na tela de configurações.";
            var (ok, message) = await SwitchAsync(engine, model, ct);
            return ok ? message : $"Erro: {message}";
        }) { Caution = Caution.AfterExternalContent };

    /// <summary>Acha o modelo pelo jeito que se fala: "3.1 flash lite", "Gemini 3.8", "qwen 3".</summary>
    internal static IReadOnlyList<string> Match(string requested, IReadOnlyList<string> available)
    {
        var exact = available.Where(m => m.Equals(requested.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0) return exact;
        var wanted = Words(requested);
        if (wanted.Count == 0) return [];
        var hits = available.Where(m => wanted.IsSubsetOf(Words(m))).ToList();
        var same = hits.Where(m => Words(m).SetEquals(wanted)).ToList();
        return same.Count == 1 ? same : hits;
    }

    private static HashSet<string> Words(string text) =>
        Regex.Matches(text.ToLowerInvariant().Replace(',', '.'), @"\d+(?:\.\d+)*|[a-z]+").Select(m => m.Value)
            .Where(w => w is not ("gemini" or "modelo" or "google" or "o" or "do" or "da")).ToHashSet();

    private IChatEngine Find(string? id) => string.IsNullOrWhiteSpace(id) || id == EngineRouter.Auto
        ? router.ResolveActive()
        : router.Find(id) ?? (id == "ollama" ? router.Local : null) /* no celular, o local é outro */ ?? throw new ArgumentException($"não conheço o serviço {id}");

    private Task SaveAsync(Action<AssistantSettings> change, CancellationToken ct)
    {
        var next = JsonSettingsStore.Clone(settings.Current);
        change(next);
        return settings.SaveAsync(next, ct);
    }
}
