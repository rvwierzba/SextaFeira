using SextaFeira.Application.Agent;

namespace SextaFeira.Infrastructure.Mcp;

public sealed record ServiceField(string Id, string Label);

/// <summary>Receita para conectar um serviço: o que cadastrar, onde e com as menores permissões que resolvem.</summary>
/// <param name="Group">Serviços do mesmo grupo dividem a mesma chave (Gmail e Agenda usam um só cadastro do Google).</param>
public sealed record ServiceRecipe(
    string Id, string Name, string Does, string Url, string[] Aliases, string[] Steps, string? KeyUrl, ServiceField[] Fields,
    string? Group = null, string[]? Scopes = null, string? LoginProbe = null)
{
    public string SecretsId => Group ?? Id;

    public McpServerConfig ToConfig(IReadOnlyDictionary<string, string> values)
    {
        var config = new McpServerConfig { Url = Url, Scopes = Scopes, LoginProbe = LoginProbe };
        if (values.TryGetValue("token", out var token)) config.Headers = new() { ["Authorization"] = $"Bearer {token}" };
        config.ClientId = values.GetValueOrDefault("clientId");
        config.ClientSecret = values.GetValueOrDefault("clientSecret");
        if (Group != "google") return config;
        config.GoogleLogin = true;
        // O Google só devolve login duradouro com estes dois parâmetros.
        config.LoginParameters = new() { ["access_type"] = "offline", ["prompt"] = "consent" };
        return config;
    }
}

public static class ServiceCatalog
{
    private const string GoogleSetup = "https://console.cloud.google.com/auth/overview/personal?apis=ws,wsmcp,tasksmcp&clientType=web&isAgent=true";
    private static readonly string[] GoogleSteps =
    [
        "Abra a página do Google e crie (ou escolha) um projeto.",
        "Dê um nome e cole o endereço de retorno abaixo no campo de URI de redirecionamento.",
        "Aceite a política, continue e copie o ID e o segredo do cliente para cá.",
    ];
    private static readonly ServiceField[] GoogleFields = [new("clientId", "ID do cliente"), new("clientSecret", "Segredo do cliente")];
    private const string GoogleScope = "https://www.googleapis.com/auth/";

    // Endereços oficiais, conferidos em 21/12/2026.
    public static IReadOnlyList<ServiceRecipe> All { get; } =
    [
        new("gmail", "Gmail", "Ler e resumir seus e-mails. Sem permissão para enviar ou apagar.", "https://gmailmcp.googleapis.com/mcp/v1",
            ["gmail", "email", "e mail", "correio"], GoogleSteps, GoogleSetup, GoogleFields, "google", [GoogleScope + "gmail.readonly"], "list_labels"),
        new("agenda", "Google Agenda", "Ver e marcar compromissos. Marcar, mudar ou apagar pede o seu sim.", "https://calendarmcp.googleapis.com/mcp/v1",
            ["agenda", "calendario", "calendar"], GoogleSteps, GoogleSetup, GoogleFields, "google",
            [GoogleScope + "calendar.calendarlist.readonly", GoogleScope + "calendar.events"], "list_calendars"),
        new("notion", "Notion", "Buscar, ler e criar páginas.", "https://mcp.notion.com/mcp",
            ["notion"], ["Clique em conectar e entre na sua conta do Notion. Não precisa de chave."], null, []),
        new("github", "GitHub", "Ver repositórios, issues e pull requests.", "https://api.githubcopilot.com/mcp/",
            ["github", "git hub"], ["Crie um token só com os repositórios e permissões que ela pode usar.", "Copie o token e cole aqui."],
            "https://github.com/settings/personal-access-tokens/new", [new("token", "Token")]),
    ];

    public static ServiceRecipe? Find(string spoken)
    {
        var text = $" {WakeWord.Normalize(spoken)} ";
        return All.FirstOrDefault(s => s.Id == text.Trim()) ?? All.FirstOrDefault(s => s.Aliases.Any(a => text.Contains($" {a} ")));
    }
}
