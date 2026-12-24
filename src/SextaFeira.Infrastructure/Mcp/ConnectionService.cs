using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// "Se conecta com o Gmail": por voz ela só abre a janela. A pessoa clica, entra na conta dela no site do próprio serviço e
/// autoriza. Senhas nunca passam por aqui; o que fica guardado é o acesso que o serviço devolve.
/// </summary>
public sealed class ConnectionService(ConnectionStore store, McpManager mcp, DirectLogins direct, AutomationPanel panel)
{
    public const string All = "todos";

    /// <summary>Pediram por voz ou texto para conectar: a tela abre este serviço, ou a janela com todos.</summary>
    public event Action<string>? SetupRequested;

    public sealed record Part(string Name, string State, string Detail);
    /// <param name="Parts">Os serviços que este login cobre, quando é mais de um.</param>
    public sealed record View(string Id, string Name, string Does, string[] Steps, string? KeyUrl, ServiceField[] Fields,
        bool HasSecrets, string State, string Detail, string? LoginUrl, string? CallbackUrl, IReadOnlyList<Part> Parts);

    /// <summary>O que aparece como um cartão só: os serviços do Google dividem o mesmo login.</summary>
    public static string CardOf(ServiceRecipe s) => s.Group ?? s.Id;
    public static IReadOnlyList<ServiceRecipe>? Recipes(string card) => ServiceCatalog.All.Where(s => CardOf(s) == card).ToList() is { Count: > 0 } l ? l : null;

    public IReadOnlyList<View> List()
    {
        var connected = store.Connected().Select(s => s.Id).ToHashSet();
        var status = mcp.GetStatus().ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        return ServiceCatalog.All.GroupBy(CardOf).Select(card =>
        {
            var s = card.First();
            var parts = card.Select(r =>
            {
                if (!connected.Contains(r.Id)) return (r.Name, State: "desconectado", Detail: "", LoginUrl: (string?)null);
                if (r.Direct != null) { var d = direct.Describe(r); return (r.Name, d.State, d.Detail, d.LoginUrl); }
                if (r.Own) return (r.Name, "conectado", "", null); // só é guardado depois de responder
                var live = status.GetValueOrDefault(r.Id);
                return (r.Name, State: live?.State ?? "desconectado", Detail: live?.Detail ?? "", LoginUrl: live?.PendingLoginUrl);
            }).ToList();
            var google = parts.Count > 1;
            // O estado que pede atenção primeiro; "incompleto" = o login antigo só cobria parte dos serviços.
            var main = parts.FirstOrDefault(p => p.State is "aguardando login" or "conectando");
            if (main.Name == null) main = parts.All(p => p.State == parts[0].State) ? parts[0] : parts.FirstOrDefault(p => p.State is "erro" or "precisa de login");
            if (main.Name == null) main = ("", "incompleto", "", null);
            return new View(card.Key, google ? "Google" : s.Name, google ? "Ler o Gmail, ver e marcar na Agenda, e achar, ler e guardar arquivos no Drive e no Google Docs." : s.Does,
                s.Steps, s.KeyUrl, s.Fields, s.Fields.Length > 0 && s.Fields.All(f => store.Secrets(s).ContainsKey(f.Id)), main.State, main.Detail, main.LoginUrl,
                s.Fields.Any(f => f.Id == "clientId") ? s.Direct is { } login ? direct.CallbackUrl(login) : mcp.CallbackUrl : null,
                google ? parts.Select(p => new Part(p.Name, p.State, p.Detail)).ToList() : []);
        }).ToList();
    }

    public async Task<string?> ConnectAsync(string card, IReadOnlyDictionary<string, string?> values)
    {
        var recipes = Recipes(card)!;
        var before = store.Secrets(recipes[0]);
        if (recipes[0].Own && AutomationPanel.Parse(values.GetValueOrDefault("token")) is { } link) values = new Dictionary<string, string?> { ["token"] = link.Link };
        foreach (var s in recipes) if (store.Save(s, values) is { } missing) return $"Preencha o campo \"{missing}\".";
        if (recipes[0].Own)
        {
            panel.Forget();
            if (await panel.CheckAsync() is not { } wrong) return null;
            // O que não respondeu não fica guardado; se já havia um que funcionava, ele volta.
            if (before.Count > 0) store.Save(recipes[0], before.ToDictionary(b => b.Key, b => (string?)b.Value)); else store.Remove(recipes[0]);
            return wrong;
        }
        if (card == ServiceCatalog.Google) await mcp.StartGoogleAsync();
        else if (recipes[0].Direct != null) direct.Start(recipes[0]);
        else await mcp.StartServiceAsync(recipes[0], interactive: true);
        return null;
    }

    public async Task DisconnectAsync(string card)
    {
        var recipes = Recipes(card)!;
        foreach (var s in recipes) store.Remove(s);
        if (card == ServiceCatalog.Google) await mcp.StopGoogleAsync();
        else if (recipes[0].Own) panel.Forget();
        else if (recipes[0].Direct != null) direct.Stop(recipes[0]);
        else await mcp.StopServiceAsync(recipes[0]);
    }

    public bool IsConnected(string id) => store.Connected().FirstOrDefault(s => s.Id == id) is { } s && (s.Own || (s.Direct != null ? direct.Describe(s).State : mcp.IsConnected(id) ? "conectado" : "") == "conectado");

    /// <summary>Abre a janela na tela. Vazio = todos os serviços.</summary>
    public void Show(string card = All) => SetupRequested?.Invoke(card);

    public ITool CreateTool() => new FunctionTool("builtin", "connect_service",
        "Abre na tela a janela para o usuário conectar um serviço (gmail, agenda, drive, spotify, linkedin, notion, github, automacoes) ou, sem nome, todos.",
        """{"type":"object","properties":{"service":{"type":"string","description":"nome do serviço; vazio para ver todos"}}}""",
        (a, _, _) =>
        {
            var spoken = a.Str("service") ?? "";
            if (spoken.Trim().Length == 0)
            {
                Show();
                var on = List().Where(s => s.State is "conectado" or "incompleto").Select(s => s.Name).ToList();
                return Task.FromResult($"Abri a janela de serviços. {(on.Count == 0 ? "Nenhum está conectado ainda." : $"Já conectado: {string.Join(", ", on)}.")}");
            }
            if (ServiceCatalog.Find(spoken) is not { } service)
            {
                Show();
                return Task.FromResult($"Ainda não sei conectar {spoken}. Abri a janela com os que eu sei.");
            }
            Show(CardOf(service));
            var name = service.Group == ServiceCatalog.Google ? "Google" : service.Name;
            var ready = service.Fields.Length == 0 || store.Secrets(service).Count > 0;
            return Task.FromResult(ready ? $"Abri a janela do {name}. É só clicar em entrar e autorizar na sua conta."
                : service.Own ? "Abri a tela do painel. Falta colar o link que ele copia em Configurar." : service.Fields.Any(f => f.Id == "token") ? $"Abri a janela do {name}. Ele pede um token, e a tela mostra onde criar."
                : $"Abri a janela do {name}. Na primeira vez falta um registro no site dele, e a tela mostra o passo a passo. Depois disso é só clicar.");
        }) { AnswersDirectly = true };
}
