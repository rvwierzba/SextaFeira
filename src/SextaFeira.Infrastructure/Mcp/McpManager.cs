using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>Uma entrada de data/mcp.json (mesmo formato do Claude Desktop / Cursor / VS Code).</summary>
public sealed class McpServerConfig
{
    public string? Command { get; set; }
    public List<string>? Args { get; set; }
    public Dictionary<string, string>? Env { get; set; }
    public string? Url { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public bool Disabled { get; set; }
    /// <summary>Cadastro próprio no serviço, para os que não aceitam registro automático (Google).</summary>
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    /// <summary>Permissões pedidas no login. Sem isto, a biblioteca pede TODAS as que o serviço oferece.</summary>
    public string[]? Scopes { get; set; }
    public Dictionary<string, string>? LoginParameters { get; set; }
    /// <summary>Ferramenta de leitura chamada ao conectar, para serviços que só pedem login na primeira chamada.</summary>
    public string? LoginProbe { get; set; }
    /// <summary>Ver <see cref="GoogleLoginHandler"/>.</summary>
    public bool GoogleLogin { get; set; }
    /// <summary>Onde guardar o login, quando é dividido entre serviços. Só o código define: nunca vem do mcp.json.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? TokenFile { get; set; }
}

public sealed record McpServerStatus(string Name, string Transport, string State, string Detail, int ToolCount, string? PendingLoginUrl);

/// <summary>
/// Conecta aos servidores MCP declarados em data/mcp.json e expõe as ferramentas deles para a assistente.
/// Servidores remotos (HTTP) com OAuth pedem login uma única vez, por um link na tela; os tokens ficam salvos.
/// </summary>
public sealed class McpManager : IToolProvider, IHostedService, IAsyncDisposable
{
    private static readonly TimeSpan LoginTime = TimeSpan.FromMinutes(10); // cadastrar e entrar no serviço leva um tempo
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    private readonly ILogger<McpManager> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ConcurrentDictionary<string, Connection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly IConfiguration _config;
    private readonly ConnectionStore _store;
    private readonly LoginCallbacks _logins;
    private readonly SecretFiles _files;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    private sealed class Connection
    {
        public required string Name { get; init; }
        public required string Transport { get; init; }
        public McpClient? Client { get; set; }
        public List<ITool> Tools { get; set; } = [];
        public string State { get; set; } = "conectando";
        public string Detail { get; set; } = "";
        public string? PendingLoginUrl { get; set; }
        /// <summary>Alguém está na tela pedindo para conectar. Ao ligar o computador, ela não abre logins sozinha.</summary>
        public bool Interactive { get; init; }
        public CancellationTokenSource Cts { get; } = new();
    }

    /// <summary>Endereço de retorno do login. Usa a porta do próprio servidor, que também está aberta no Docker.</summary>
    public string CallbackUrl { get; }

    public McpManager(ILogger<McpManager> logger, ILoggerFactory loggerFactory, ConnectionStore store, LoginCallbacks logins, IConfiguration config, SecretFiles? files = null)
    {
        CallbackUrl = $"http://localhost:{config["HttpPort"] ?? "5000"}/oauth/callback";
        _config = config;
        _store = store;
        _logins = logins;
        _files = files ?? new();
        _logger = logger;
        _loggerFactory = loggerFactory;
    }

    public event Action? Changed;

    public IReadOnlyList<ITool> GetTools() => _connections.Values.SelectMany(c => c.Tools).ToList();

    public IReadOnlyList<McpServerStatus> GetStatus() =>
        _connections.Values.OrderBy(c => c.Name)
            .Select(c => new McpServerStatus(c.Name, c.Transport, c.State, c.Detail, c.Tools.Count, c.PendingLoginUrl)).ToList();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        EnsureConfigExists();
        _ = Task.Run(() => ReloadAsync(interactive: false), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken) => await DisposeAsync();

    public string ReadConfigText() => File.Exists(DataPaths.McpConfig) ? File.ReadAllText(DataPaths.McpConfig) : "";

    public async Task SaveConfigTextAsync(string json, CancellationToken ct)
    {
        // Valida antes de salvar.
        _ = ParseConfig(json);
        await File.WriteAllTextAsync(DataPaths.McpConfig, json, ct);
        await ReloadAsync();
    }

    /// <summary>Reconecta tudo. Volta assim que começa: o login de um serviço pode levar minutos.</summary>
    public async Task ReloadAsync(bool interactive = true)
    {
        await _reloadLock.WaitAsync();
        try
        {
            foreach (var name in _connections.Keys) await StopAsync(name);

            Dictionary<string, McpServerConfig> servers = new(StringComparer.OrdinalIgnoreCase);
            try { servers = ParseConfig(ReadConfigText()); }
            catch (Exception ex) { _logger.LogWarning(ex, "data/mcp.json inválido."); }
            foreach (var service in _store.Connected().Where(s => s.Direct == null && !s.Own)) servers[service.Id] = ConfigFor(service);

            foreach (var (name, config) in servers.Where(s => !s.Value.Disabled)) _ = Start(name, config, interactive);
        }
        finally { _reloadLock.Release(); }
        Changed?.Invoke();
    }

    public async Task StartServiceAsync(ServiceRecipe service, bool interactive)
    {
        await _reloadLock.WaitAsync();
        try
        {
            await StopAsync(service.Id);
            _ = Start(service.Id, ConfigFor(service), interactive);
        }
        finally { _reloadLock.Release(); }
    }

    /// <summary>Um login só, com as permissões de todos os serviços do Google. O primeiro entra; os outros reaproveitam.</summary>
    public async Task StartGoogleAsync()
    {
        await _reloadLock.WaitAsync();
        try
        {
            foreach (var s in ServiceCatalog.GoogleServices) await StopAsync(s.Id);
            File.Delete(GoogleTokens);
            var (first, rest) = (ServiceCatalog.GoogleServices[0], ServiceCatalog.GoogleServices.Skip(1).ToList());
            var login = Start(first.Id, Google(first), interactive: true);
            var mine = _connections[first.Id];
            _ = Task.Run(async () =>
            {
                await login;
                // Mesmo que o primeiro serviço tenha falhado, o login pode ter valido.
                if (mine.Cts.IsCancellationRequested || !File.Exists(GoogleTokens)) return;
                await _reloadLock.WaitAsync();
                try { foreach (var s in rest) { await StopAsync(s.Id); _ = Start(s.Id, Google(s), interactive: false); } }
                finally { _reloadLock.Release(); }
            });
        }
        finally { _reloadLock.Release(); }

        McpServerConfig Google(ServiceRecipe s) { var config = ConfigFor(s); config.TokenFile = GoogleTokens; config.Scopes = ServiceCatalog.GoogleScopes; return config; }
    }

    public async Task StopGoogleAsync()
    {
        await _reloadLock.WaitAsync();
        try
        {
            foreach (var s in ServiceCatalog.GoogleServices) await StopAsync(s.Id);
            foreach (var file in ServiceCatalog.GoogleServices.Select(s => TokenPath(s.Id)).Append(GoogleTokens).Where(File.Exists))
            {
                await RevokeAsync(await new FileTokenCache(file, _files).GetTokensAsync(CancellationToken.None));
                File.Delete(file);
            }
        }
        finally { _reloadLock.Release(); }
        Changed?.Invoke();
    }

    /// <summary>Apagar daqui não basta: o Google também precisa esquecer. Sem internet, a pessoa ainda pode tirar o acesso na conta dela.</summary>
    private async Task RevokeAsync(TokenContainer? tokens)
    {
        if (_config["KeepGoogleGrant"] == "true") return; // no celular: o mesmo acesso continua valendo no computador
        if ((tokens?.RefreshToken ?? tokens?.AccessToken) is not { Length: > 0 } token) return;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var _ = await client.PostAsync(_config["ServiceUrls:google-revoke"] ?? "https://oauth2.googleapis.com/revoke", new FormUrlEncodedContent([new("token", token)]));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { _logger.LogWarning("Não consegui avisar o Google para revogar o acesso."); }
    }

    /// <summary>Chamada feita pelo código, não pelo modelo (guardar no Drive um documento que a pessoa pediu).</summary>
    public async Task<(bool Ok, string Text)> CallAsync(string service, string tool, IReadOnlyDictionary<string, object?> args, CancellationToken ct)
    {
        if (!_connections.TryGetValue(service, out var conn) || conn.Client is not { } client) return (false, "não conectado");
        var result = await client.CallToolAsync(tool, args, cancellationToken: ct);
        return (result.IsError != true, string.Join('\n', result.Content.OfType<TextContentBlock>().Select(t => t.Text)));
    }

    public bool IsConnected(string service) => _connections.TryGetValue(service, out var c) && c.State == "conectado";

    /// <summary>Desconecta e esquece o login.</summary>
    public async Task StopServiceAsync(ServiceRecipe service)
    {
        await _reloadLock.WaitAsync();
        try { await StopAsync(service.Id); File.Delete(TokenPath(service.Id)); }
        finally { _reloadLock.Release(); }
        Changed?.Invoke();
    }

    /// <summary>ServiceUrls:github=https://... troca o endereço oficial (servidor da empresa, testes).</summary>
    private McpServerConfig ConfigFor(ServiceRecipe service)
    {
        var config = service.ToConfig(_store.Secrets(service));
        if (_config[$"ServiceUrls:{service.Id}"] is { Length: > 0 } url) config.Url = url;
        // Quem conectou o Gmail antes do login único continua com o token antigo, até entrar de novo.
        if (config.GoogleLogin && File.Exists(GoogleTokens)) { config.TokenFile = GoogleTokens; config.Scopes = ServiceCatalog.GoogleScopes; }
        return config;
    }

    internal static string GoogleTokens => TokenPath(ServiceCatalog.Google);
    private static string TokenPath(string name) => Path.Combine(DataPaths.McpTokens, Sanitize(name) + ".json");

    private async Task StopAsync(string name)
    {
        if (!_connections.TryRemove(name, out var old)) return;
        old.Cts.Cancel();
        if (old.Client != null) await SafeDispose(old.Client);
    }

    private Task Start(string name, McpServerConfig config, bool interactive)
    {
        var conn = new Connection { Name = name, Transport = config.Url != null ? "http" : "stdio", Interactive = interactive };
        _connections[name] = conn;
        return Task.Run(() => ConnectAsync(conn, config, conn.Cts.Token));
    }

    private async Task ConnectAsync(Connection conn, McpServerConfig config, CancellationToken ct)
    {
        var name = conn.Name;
        McpClient? client = null;
        try
        {
            IClientTransport transport = config.Url != null
                ? new HttpClientTransport(new HttpClientTransportOptions
                {
                    Name = name,
                    Endpoint = new Uri(config.Url),
                    AdditionalHeaders = config.Headers,
                    OAuth = new ClientOAuthOptions
                    {
                        RedirectUri = new Uri(CallbackUrl),
                        AuthorizationCallbackHandler = async (login, token) => await LoginAsync(conn, login.AuthorizationUri, token),
                        ClientId = config.ClientId,
                        ClientSecret = config.ClientSecret,
                        ScopeSelector = config.Scopes is { } scopes ? _ => scopes : null,
                        AdditionalAuthorizationParameters = config.LoginParameters ?? [],
                        DynamicClientRegistration = new() { ClientName = "Sexta-Feira" },
                        TokenCache = new FileTokenCache(config.TokenFile ?? TokenPath(name), _files),
                    },
                }, config.GoogleLogin ? new HttpClient(new GoogleLoginHandler()) { Timeout = Timeout.InfiniteTimeSpan } : new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
                    _loggerFactory, ownsHttpClient: true)
                : new StdioClientTransport(new StdioClientTransportOptions
                {
                    Name = name,
                    Command = config.Command ?? throw new InvalidOperationException("Faltou 'command' ou 'url'."),
                    Arguments = config.Args ?? [],
                    EnvironmentVariables = config.Env?.ToDictionary(kv => kv.Key, kv => (string?)kv.Value),
                }, _loggerFactory);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(conn.Interactive ? LoginTime : TimeSpan.FromMinutes(2));
            client = await McpClient.CreateAsync(transport, new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "sexta-feira", Version = "3.0" }
            }, _loggerFactory, timeout.Token);

            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            if (config.LoginProbe is { } probe && await client.CallToolAsync(probe, cancellationToken: timeout.Token) is { IsError: true } refused)
                throw new InvalidOperationException(string.Join(" ", refused.Content.OfType<TextContentBlock>().Select(t => t.Text)));
            ct.ThrowIfCancellationRequested();
            conn.Client = client;
            var recipe = ServiceCatalog.All.FirstOrDefault(r => r.Id == name);
            var chosen = tools.Where(t => recipe?.Tools?.ContainsKey(t.Name) == true).ToList();
            // Se o serviço renomear tudo, é melhor oferecer todas do que nenhuma.
            conn.Tools = (chosen.Count > 0 ? chosen : tools).Select(t => (ITool)new McpTool(name, t, recipe)).ToList();
            conn.State = "conectado";
            conn.Detail = $"{conn.Tools.Count} ferramentas";
            conn.PendingLoginUrl = null;
            _logger.LogInformation("MCP {Server}: {Count} ferramentas.", name, conn.Tools.Count);
        }
        catch (Exception ex)
        {
            if (client != null) await SafeDispose(client);
            conn.PendingLoginUrl = null;
            conn.State = ex.GetBaseException() is LoginNeededException ? "precisa de login" : "erro";
            conn.Detail = ex is OperationCanceledException ? "Demorou demais. Tente conectar de novo." : ex.GetBaseException() is System.Net.Sockets.SocketException or IOException ? "O serviço não respondeu. Confira a internet e tente de novo." : ex.GetBaseException().Message;
            _logger.LogWarning(ex, "Falha ao conectar no servidor MCP {Server}", name);
        }
        Changed?.Invoke();
    }

    private sealed class LoginNeededException() : Exception("O login venceu. Conecte de novo nas configurações.");

    /// <summary>Abre o login no navegador do computador e espera o retorno em <see cref="CallbackUrl"/>.</summary>
    private async Task<AuthorizationResult> LoginAsync(Connection conn, Uri authorizationUri, CancellationToken ct)
    {
        if (!conn.Interactive) throw new LoginNeededException();
        conn.Detail = "Entre na sua conta pelo link.";
        conn.PendingLoginUrl = authorizationUri.ToString();
        conn.State = "aguardando login";
        Changed?.Invoke();
        var result = await _logins.WaitAsync(authorizationUri, ct);
        conn.PendingLoginUrl = null;
        conn.State = "conectando";
        return result;
    }

    private static Dictionary<string, McpServerConfig> ParseConfig(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var servers = root?["mcpServers"] ?? root?["servers"];
        if (servers is not JsonObject obj) return [];
        var result = new Dictionary<string, McpServerConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in obj)
        {
            if (key.StartsWith("_") || value is null) continue; // "_exemplo": comentários/modelos
            result[key] = value.Deserialize<McpServerConfig>(JsonOptions) ?? new();
        }
        return result;
    }

    private static void EnsureConfigExists()
    {
        Directory.CreateDirectory(DataPaths.McpTokens);
        if (File.Exists(DataPaths.McpConfig)) return;
        File.WriteAllText(DataPaths.McpConfig, """
            {
              // Servidores MCP no mesmo formato do Claude Desktop / Cursor / VS Code.
              // Chaves que começam com "_" são ignoradas: renomeie (tire o "_") para ativar.
              // Servidores remotos (url) com OAuth abrem o login no navegador uma vez e guardam o token.
              "mcpServers": {
                "_arquivos": {
                  "command": "npx",
                  "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\Users\\SEU_USUARIO\\Documents"]
                },
                "_github": {
                  "url": "https://api.githubcopilot.com/mcp/"
                },
                "_navegador": {
                  "command": "npx",
                  "args": ["-y", "@playwright/mcp@latest"]
                }
              }
            }
            """);
    }

    internal static string Sanitize(string s) => Regex.Replace(s, "[^a-zA-Z0-9_-]", "_");

    private static async Task SafeDispose(McpClient client)
    {
        try { await client.DisposeAsync(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var name in _connections.Keys) await StopAsync(name);
    }
}

/// <summary>Adapta uma ferramenta MCP para o contrato interno <see cref="ITool"/>.</summary>
internal sealed class McpTool : ITool
{
    private readonly McpClientTool _tool;
    private readonly string _server;
    private readonly ServiceRecipe? _recipe;

    public McpTool(string server, McpClientTool tool, ServiceRecipe? recipe = null)
    {
        _tool = tool;
        _server = server;
        _recipe = recipe;
        Source = "mcp:" + server;
        var name = $"{McpManager.Sanitize(server)}__{McpManager.Sanitize(tool.Name)}";
        if (name.Length > 64) name = name[..64];
        var schema = tool.JsonSchema.ValueKind == JsonValueKind.Object
            ? tool.JsonSchema
            : JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement;
        var description = recipe?.Tools?.GetValueOrDefault(tool.Name) ?? tool.Description;
        Spec = new ToolSpec(name, string.IsNullOrWhiteSpace(description) ? tool.Name : description, Slim(KeepParameters(schema, recipe?.Parameters)));
        Topics = recipe?.Topics ?? [];
    }

    public ToolSpec Spec { get; }
    public string Source { get; }
    public IReadOnlyList<string> Topics { get; }
    /// <summary>Fora do catálogo não se sabe o que faz: pode buscar um endereço, por exemplo.</summary>
    public Caution Caution => _recipe == null ? Caution.AfterPrivateContent : Caution.None;

    /// <summary>
    /// Só o que o serviço declara como leitura roda direto. Os outros rótulos não bastam: o Google marca como
    /// inofensivo criar evento (que manda convite) e criar filtro de e-mail.
    /// </summary>
    public ApprovalRequest? RequiresApproval(JsonElement arguments) =>
        _tool.ProtocolTool.Annotations?.ReadOnlyHint == true ? null : Approval.Describe(_server, _tool.ProtocolTool.Name, arguments);

    public async Task<string> InvokeAsync(JsonElement arguments, ToolContext context, CancellationToken ct)
    {
        var args = new Dictionary<string, object?>();
        if (arguments.ValueKind == JsonValueKind.Object)
            foreach (var p in arguments.EnumerateObject().Where(p => _recipe?.Parameters?.Contains(p.Name) != false)) args[p.Name] = p.Value.Clone();
        foreach (var (key, value) in _recipe?.FixedArguments.GetValueOrDefault(_tool.ProtocolTool.Name) ?? []) args[key] = value;

        var result = await _tool.CallAsync(args, cancellationToken: ct);
        var sb = new StringBuilder();
        foreach (var block in result.Content)
        {
            switch (block)
            {
                case TextContentBlock t: sb.AppendLine(DropNoise(t.Text, _recipe?.Noise ?? [])); break;
                case ImageContentBlock: sb.AppendLine("[imagem]"); break;
                default: sb.AppendLine($"[{block.Type}]"); break;
            }
        }
        var text = sb.ToString().Trim();
        return result.IsError == true ? $"Erro: {text}" : (text.Length == 0 ? "OK." : text);
    }

    internal static JsonElement KeepParameters(JsonElement schema, string[]? allowed)
    {
        if (allowed == null || JsonNode.Parse(schema.GetRawText()) is not JsonObject root || root["properties"] is not JsonObject properties) return schema;
        foreach (var name in properties.Select(p => p.Key).Where(k => !allowed.Contains(k)).ToList()) properties.Remove(name);
        return JsonSerializer.SerializeToElement(root);
    }

    private const int DescriptionChars = 200;
    // O que só serve a quem programa; o modelo não usa.
    private static readonly string[] Useless = ["x-google-enum-descriptions", "readOnly", "deprecated", "format", "title", "default", "examples", "$schema"];

    /// <summary>
    /// Só o que o modelo precisa para chamar. O da agenda tem 10 mil letras para marcar um evento, e vai junto a cada fala:
    /// no Gemma, duas falas gastavam o limite do minuto.
    /// </summary>
    internal static JsonElement Slim(JsonElement schema)
    {
        if (JsonNode.Parse(schema.GetRawText()) is not JsonObject root) return schema;
        root.Remove("description");
        Trim(root);
        if (!root.Where(p => p.Key != "$defs").Any(p => p.Value?.ToJsonString().Contains("#/$defs/", StringComparison.Ordinal) == true)) root.Remove("$defs");
        return JsonSerializer.SerializeToElement(root);

        static void Trim(JsonNode? node)
        {
            if (node is JsonArray list) { foreach (var item in list) Trim(item); return; }
            if (node is not JsonObject o) return;
            foreach (var (key, value) in o.ToList())
            {
                // Dentro de "properties" as chaves são nomes de campos: um campo pode se chamar "title".
                if (key is "properties" or "$defs" && value is JsonObject fields) { foreach (var (_, field) in fields.ToList()) Trim(field); continue; }
                if (Useless.Contains(key)) o.Remove(key);
                else if (key == "description" && value is JsonValue text && text.TryGetValue<string>(out var said) && said.Length > DescriptionChars)
                    o[key] = said[..(said.LastIndexOf(' ', DescriptionChars) is > 0 and var at ? at : DescriptionChars)].TrimEnd(',', ';', '.', ' ') + ".";
                else Trim(value);
            }
        }
    }

    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Tira os campos inúteis de um resultado em JSON. Texto comum passa como veio.</summary>
    internal static string DropNoise(string text, string[] noise)
    {
        if (noise.Length == 0 || !text.TrimStart().StartsWith('{')) return text;
        try
        {
            var node = JsonNode.Parse(text);
            Drop(node);
            return node!.ToJsonString(Readable);
        }
        catch (JsonException) { return text; }

        void Drop(JsonNode? n)
        {
            if (n is JsonArray list) foreach (var item in list) Drop(item);
            if (n is not JsonObject o) return;
            foreach (var key in noise) o.Remove(key);
            foreach (var (_, child) in o) Drop(child);
        }
    }
}
