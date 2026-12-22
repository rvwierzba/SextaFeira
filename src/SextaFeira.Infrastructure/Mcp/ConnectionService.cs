using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>"Se conecta com o Gmail": por voz ela só abre o formulário. As chaves entram na tela e nunca passam pelo modelo de IA.</summary>
public sealed class ConnectionService(ConnectionStore store, McpManager mcp)
{
    /// <summary>Pediram por voz ou texto para conectar um serviço: a tela abre o formulário dele.</summary>
    public event Action<string>? SetupRequested;

    public sealed record View(string Id, string Name, string Does, string[] Steps, string? KeyUrl, ServiceField[] Fields,
        bool HasSecrets, string State, string Detail, string? LoginUrl);

    public IReadOnlyList<View> List()
    {
        var connected = store.Connected().Select(s => s.Id).ToHashSet();
        var status = mcp.GetStatus().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        return ServiceCatalog.All.Select(s =>
        {
            var live = connected.Contains(s.Id) ? status.GetValueOrDefault(s.Id) : null;
            return new View(s.Id, s.Name, s.Does, s.Steps, s.KeyUrl, s.Fields, s.Fields.Length > 0 && store.Secrets(s).Count > 0,
                live?.State ?? "desconectado", live?.Detail ?? "", live?.PendingLoginUrl);
        }).ToList();
    }

    public async Task<string?> ConnectAsync(ServiceRecipe service, IReadOnlyDictionary<string, string?> values)
    {
        if (store.Save(service, values) is { } missing) return $"Preencha o campo \"{missing}\".";
        await mcp.StartServiceAsync(service, interactive: true);
        return null;
    }

    public async Task DisconnectAsync(ServiceRecipe service)
    {
        store.Remove(service);
        await mcp.StopServiceAsync(service);
    }

    public ITool CreateTool() => new FunctionTool("builtin", "connect_service",
        "Conecta um serviço externo do usuário (abre o formulário na tela) ou, sem nome, diz quais existem e quais estão conectados.",
        """{"type":"object","properties":{"service":{"type":"string","description":"nome do serviço, ex.: gmail, agenda, notion, github"}}}""",
        (a, _, _) =>
        {
            var spoken = a.Str("service") ?? "";
            var all = string.Join(", ", List().Select(s => $"{s.Name} ({s.State})"));
            if (spoken.Trim().Length == 0) return Task.FromResult($"Serviços: {all}.");
            if (ServiceCatalog.Find(spoken) is not { } service)
                return Task.FromResult($"Erro: ainda não sei conectar \"{spoken}\". Sei conectar: {all}.");
            SetupRequested?.Invoke(service.Id);
            return Task.FromResult($"Formulário do {service.Name} aberto na tela, ainda NÃO conectado. Diga em uma frase o que fazer: {(service.Fields.Length == 0 || store.Secrets(service).Count > 0 ? "clicar no botão de entrar e autorizar." : string.Join(" ", service.Steps))}");
        });
}
