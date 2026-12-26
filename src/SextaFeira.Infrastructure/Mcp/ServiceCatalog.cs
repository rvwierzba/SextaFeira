using SextaFeira.Application.Agent;

namespace SextaFeira.Infrastructure.Mcp;

public sealed record ServiceField(string Id, string Label);

/// <summary>Receita para conectar um serviço: o que cadastrar, onde e com as menores permissões que resolvem.</summary>
/// <param name="Group">Serviços do mesmo grupo dividem a mesma chave (Gmail e Agenda usam um só cadastro do Google).</param>
public sealed record ServiceRecipe(
    string Id, string Name, string Does, string Url, string[] Aliases, string[] Steps, string? KeyUrl, ServiceField[] Fields,
    string? Group = null, string[]? Scopes = null, string? LoginProbe = null)
{
    /// <summary>
    /// Inícios de palavra que trazem as ferramentas para a conversa. Só para serviços com muitas: mudar o conjunto
    /// no meio da conversa obriga o modelo local a reler tudo.
    /// </summary>
    public string[] Topics { get; init; } = [];

    /// <summary>Se preenchido, só estas ferramentas do serviço são usadas, com a descrição daqui. Poucas e curtas, para o modelo local acertar.</summary>
    public IReadOnlyDictionary<string, string>? Tools { get; init; }

    /// <summary>Parâmetros que o modelo pode preencher. Null = todos. Os de fora são ignorados mesmo que ele mande.</summary>
    public string[]? Parameters { get; init; }

    /// <summary>Valores fixos, por ferramenta.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, object?>> FixedArguments { get; init; } = new Dictionary<string, Dictionary<string, object?>>();

    /// <summary>Campos do resultado que só ocupam espaço no contexto (ou expõem dado sem necessidade).</summary>
    public string[] Noise { get; init; } = [];

    /// <summary>Preenchido quando o serviço não tem servidor MCP e o login é direto na API dele.</summary>
    public DirectLogin? Direct { get; init; }

    /// <summary>Não é MCP nem login: quem fala com ele é uma classe daqui (o painel de automações).</summary>
    public bool Own { get; init; }

    public string SecretsId => Group ?? Id;

    public McpServerConfig ToConfig(IReadOnlyDictionary<string, string> values)
    {
        var config = new McpServerConfig { Url = Url, Scopes = Scopes, LoginProbe = LoginProbe };
        if (values.TryGetValue("token", out var token)) config.Headers = new() { ["Authorization"] = $"Bearer {token}" };
        config.ClientId = values.GetValueOrDefault("clientId");
        config.ClientSecret = values.GetValueOrDefault("clientSecret");
        if (Group != ServiceCatalog.Google) return config;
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
    private static readonly string[] SpotifySteps =
    [
        "Abra o painel do Spotify, entre na sua conta (o Spotify exige que seja Premium) e clique em Create app.",
        "Dê um nome, cole o endereço de retorno abaixo em Redirect URIs, marque Web API e salve.",
        "Copie o Client ID para cá.",
    ];
    private static readonly string[] LinkedInSteps =
    [
        "Abra o painel do LinkedIn e crie um aplicativo. No campo da página, escolha a que o próprio LinkedIn oferece para quem não tem empresa (Default Company Page). O texto sai no seu perfil.",
        "Em Products, ative Share on LinkedIn e Sign In with LinkedIn using OpenID Connect.",
        "Em Auth, cole o endereço de retorno abaixo e copie o Client ID e o Client Secret para cá.",
    ];
    private static readonly ServiceField[] GoogleFields = [new("clientId", "ID do cliente"), new("clientSecret", "Segredo do cliente")];
    private const string GoogleScope = "https://www.googleapis.com/auth/";

    // Endereços oficiais, conferidos em 21/12/2026.
    public static IReadOnlyList<ServiceRecipe> All { get; } =
    [
        new("gmail", "Gmail", "Ler e resumir seus e-mails. Sem permissão para enviar ou apagar.", "https://gmailmcp.googleapis.com/mcp/v1",
            ["gmail", "email", "e mail", "correio"], GoogleSteps, GoogleSetup, GoogleFields, "google", [GoogleScope + "gmail.readonly"], "list_labels")
        {
            // A permissão é só de leitura: oferecer enviar ou apagar só daria erro.
            Tools = new Dictionary<string, string>
            {
                ["search_threads"] = "Busca e-mails do usuário. query usa a sintaxe do Gmail, ex.: in:inbox is:unread newer_than:2d, from:nome, subject:palavra. Devolve até 5, com id, remetente, assunto e trecho.",
                ["get_thread"] = "Lê o texto completo de um e-mail, pelo id que veio de search_threads.",
            },
            Parameters = ["query", "threadId"],
            FixedArguments = new Dictionary<string, Dictionary<string, object?>>
            {
                ["search_threads"] = new() { ["pageSize"] = 5 },
                ["get_thread"] = new() { ["messageFormat"] = "PLAIN_TEXT" }, // sem o HTML
            },
            Noise = ["viewUrl", "labelIds", "toRecipients", "ccRecipients", "bccRecipients", "addressDisplayNames", "attachmentIds", "attachments", "htmlBody", "nextPageToken", "sizeEstimate"],
        },
        new("agenda", "Google Agenda", "Ver e marcar compromissos. Marcar, mudar ou apagar pede o seu sim.", "https://calendarmcp.googleapis.com/mcp/v1",
            ["agenda", "calendario", "calendar"], GoogleSteps, GoogleSetup, GoogleFields, "google",
            [GoogleScope + "calendar.calendarlist.readonly", GoogleScope + "calendar.events"], "list_calendars")
        {
            Tools = new Dictionary<string, string>
            {
                ["list_events"] = "Lista os compromissos da agenda do usuário entre duas datas.",
                ["create_event"] = "Marca um compromisso na agenda. Precisa de título, início e fim.",
                ["update_event"] = "Altera um compromisso, pelo id que veio de list_events.",
                ["delete_event"] = "Apaga um compromisso, pelo id que veio de list_events.",
            },
            Parameters = ["summary", "startTime", "endTime", "allDay", "location", "description", "attendeeEmails", "recurrenceData", "fullText", "eventId"],
        },
        new("drive", "Google Drive", "Achar e ler seus arquivos e documentos, e guardar os que ela criar. Não apaga nem muda os que já existem.", "https://drivemcp.googleapis.com/mcp/v1",
            ["drive", "google docs", "google documentos", "google planilhas", "docs"], GoogleSteps, GoogleSetup, GoogleFields, "google", [GoogleScope + "drive.readonly", GoogleScope + "drive.file"], "list_recent_files")
        {
            Tools = new Dictionary<string, string>
            {
                ["search_files"] = "Busca arquivos e documentos no Google Drive do usuário. query usa a sintaxe do Drive, ex.: title contains 'orçamento'. Devolve até 5, com id e título.",
                ["read_file_content"] = "Lê o texto de um arquivo do Google Drive, pelo id que veio de search_files.",
            },
            Parameters = ["query", "fileId"],
            FixedArguments = new Dictionary<string, Dictionary<string, object?>> { ["search_files"] = new() { ["pageSize"] = 5, ["excludeContentSnippets"] = true } },
            Noise = ["viewUrl", "nextPageToken", "parentId", "owner", "commentThreads", "iconUrl"],
            Topics = ["drive", "docs", "documento", "planilha"],
        },
        new("spotify", "Spotify", "Tocar o que você pedir, pausar, trocar de música e mudar o volume.", "", ["spotify", "musica"], SpotifySteps, "https://developer.spotify.com/dashboard/create",
            [new("clientId", "Client ID")], Scopes: ["user-modify-playback-state", "user-read-playback-state"])
        { Direct = new("https://accounts.spotify.com/authorize", "https://accounts.spotify.com/api/token", "127.0.0.1", Pkce: true) },
        new("linkedin", "LinkedIn", "Publicar no seu perfil, sempre com o seu sim. O LinkedIn não deixa aplicativos lerem mensagens nem o feed.", "", ["linkedin", "linked in"], LinkedInSteps,
            "https://www.linkedin.com/developers/apps/new", [new("clientId", "Client ID"), new("clientSecret", "Client Secret")], Scopes: ["openid", "profile", "w_member_social"])
        { Direct = new("https://www.linkedin.com/oauth/v2/authorization", "https://www.linkedin.com/oauth/v2/accessToken", "localhost", Pkce: false) },
        new("notion", "Notion", "Buscar, ler e criar páginas.", "https://mcp.notion.com/mcp",
            ["notion"], ["Clique em entrar e autorize na sua conta do Notion."], null, []) { Topics = ["notion", "pagina", "anota"] },
        new("github", "GitHub", "Ver repositórios, issues e pull requests.", "https://api.githubcopilot.com/mcp/",
            ["github", "git hub"], ["Crie um token só com os repositórios e permissões que ela pode usar.", "Copie o token e cole aqui."],
            "https://github.com/settings/personal-access-tokens/new", [new("token", "Token")]) { Topics = ["github", "repositorio", "issue", "pull", "commit"] },
        new(AutomationPanel.Id, "Painel de automações", "Contar as vagas, os posts e as casas que as suas automações acharam, e fazer o que os botões do painel fazem.", "", ["painel", "automacoes", "automacao", "central"],
            ["No painel, toque em Configurar API.", "Toque em \"Copiar link p/ celular\".", "Cole o link aqui. Ele traz o endereço e o token juntos."], null, [new("token", "Link copiado do painel")]) { Own = true },
    ];

    public const string Google = "google";
    /// <summary>Gmail, Agenda e Drive: um login só vale para todos.</summary>
    public static IReadOnlyList<ServiceRecipe> GoogleServices { get; } = All.Where(s => s.Group == Google).ToList();
    public static string[] GoogleScopes { get; } = GoogleServices.SelectMany(s => s.Scopes ?? []).Distinct().ToArray();

    public static ServiceRecipe? Find(string spoken)
    {
        var text = $" {WakeWord.Normalize(spoken)} ";
        return All.FirstOrDefault(s => s.Id == text.Trim()) ?? All.FirstOrDefault(s => s.Aliases.Any(a => text.Contains($" {a} ")))
            ?? (text.Contains(" google ") ? All.First(s => s.Group == Google) : null);
    }
}
