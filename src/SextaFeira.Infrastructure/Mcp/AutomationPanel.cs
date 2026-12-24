using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using SextaFeira.Application.Agent;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// O painel de automações da pessoa: uma planilha atrás de um Apps Script, com a página e a explicação no GitHub. Lê e faz o
/// que os botões de lá fazem; o código do painel nunca é mudado daqui.
/// </summary>
public sealed partial class AutomationPanel(IHttpClientFactory http, ConnectionStore store, Microsoft.Extensions.Configuration.IConfiguration config)
{
    public const string Id = "painel";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1), Read = TimeSpan.FromMinutes(10);
    private static ServiceRecipe Recipe => ServiceCatalog.All.First(s => s.Id == Id);

    /// <param name="Page">A página, sem o token.</param>
    public sealed record Address(string Page, string Api, string Token)
    {
        /// <summary>O link só com o que importa: cabe melhor no QR code do celular.</summary>
        public string Link => $"{Page}#url={Api}&token={Uri.EscapeDataString(Token)}";
    }

    private readonly SemaphoreSlim _asking = new(1, 1);
    private (IReadOnlyDictionary<string, List<JsonElement>> Data, DateTime At)? _data;
    private (string Text, DateTime At)? _guide;

    public Address? Where => store.Connected().Any(s => s.Id == Id) ? Parse(store.Secrets(Recipe).GetValueOrDefault("token")) : null;

    /// <summary>O link que o painel copia em Configurar: página#url=…&amp;token=…. Só aceita o Apps Script do Google.</summary>
    public static Address? Parse(string? link)
    {
        if (!Uri.TryCreate(link?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Fragment.Length < 2) return null;
        var q = HttpUtility.ParseQueryString(uri.Fragment[1..]);
        if (q["token"]?.Trim() is not { Length: >= 12 } token || !Uri.TryCreate(q["url"]?.Trim(), UriKind.Absolute, out var api)) return null;
        return api is { Scheme: "https", Host: "script.google.com", UserInfo: "" } && Script().IsMatch(api.AbsolutePath) ? new(uri.GetLeftPart(UriPartial.Path), api.GetLeftPart(UriPartial.Path), token) : null;
    }

    [GeneratedRegex(@"^/macros/s/[\w-]+/exec$")] private static partial Regex Script();
    [GeneratedRegex(@"^https://(?<user>[\w-]+)\.github\.io/(?<repo>[\w.-]+)", RegexOptions.IgnoreCase)] private static partial Regex Pages();

    /// <summary>Nulo se o painel respondeu; senão, o motivo, para a tela.</summary>
    public async Task<string?> CheckAsync(CancellationToken ct = default)
    {
        if (Where == null) return "Este não é o link do painel. No painel, abra Configurar API e toque em \"Copiar link p/ celular\".";
        try { return await ItemsAsync(ct, fresh: true) != null ? null : "O painel não respondeu."; }
        catch (PanelException ex) { return ex.Message; }
    }

    public sealed class PanelException(string message) : Exception(message);

    /// <summary>Os itens pendentes de cada seção. Uma seção nova na planilha aparece sozinha.</summary>
    public async Task<IReadOnlyDictionary<string, List<JsonElement>>> ItemsAsync(CancellationToken ct, bool fresh = false)
    {
        await _asking.WaitAsync(ct);
        try
        {
            if (!fresh && _data is { } kept && DateTime.UtcNow - kept.At < Fresh) return kept.Data;
            var at = Where ?? throw new PanelException("O painel não está conectado.");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Root(at)}?token={Uri.EscapeDataString(at.Token)}&includeHistory=0");
            var answer = await SendAsync(request, ct);
            var data = answer.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
                ? d.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array).ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).ToList())
                : throw new PanelException("O painel respondeu num formato que eu não conheço.");
            _data = (data, DateTime.UtcNow);
            return data;
        }
        finally { _asking.Release(); }
    }

    /// <summary>O mesmo que os botões do painel: "send_draft" envia o rascunho de verdade; "update_status" muda a situação.</summary>
    public async Task ActAsync(string action, string section, string id, string? status, CancellationToken ct)
    {
        var at = Where ?? throw new PanelException("O painel não está conectado.");
        using var request = new HttpRequestMessage(HttpMethod.Post, Root(at)) { Content = new StringContent(JsonSerializer.Serialize(new { token = at.Token, action, tab = section, id, status }), Encoding.UTF8, "text/plain") };
        await SendAsync(request, ct);
        _data = null;
    }

    /// <summary>A explicação das automações, relida do repositório: se a pessoa mudar algo lá, ela acompanha.</summary>
    public async Task<string?> GuideAsync(CancellationToken ct)
    {
        if (_guide is { } kept && DateTime.UtcNow - kept.At < Read) return kept.Text;
        if (Where is not { } at || Pages().Match(at.Page) is not { Success: true } m) return null;
        try
        {
            var text = await http.CreateClient("painel").GetStringAsync($"{config["ServiceUrls:readme"] ?? "https://raw.githubusercontent.com"}/{m.Groups["user"].Value}/{m.Groups["repo"].Value}/HEAD/README.md", ct);
            _guide = (text, DateTime.UtcNow);
            return text;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested) { return _guide?.Text; }
    }

    public void Forget() { _data = null; _guide = null; }

    private string Root(Address at) => config["ServiceUrls:painel"] ?? at.Api;

    private async Task<JsonElement> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            // Sem repetir sozinho: um envio que demorou pode já ter saído.
            using var response = await http.CreateClient("painel").SendAsync(request, ct);
            var answer = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(ct));
            if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return answer;
            var why = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("error", out var e) ? e.ToString() : "";
            throw new PanelException(why.Contains("Token", StringComparison.OrdinalIgnoreCase) ? "O painel recusou o acesso. Copie o link de novo em Configurar API." : why.Contains("Rascunho", StringComparison.OrdinalIgnoreCase) ? "O rascunho não está mais no Gmail: já foi enviado ou apagado." : "O painel recusou o pedido.");
        }
        catch (JsonException) { throw new PanelException("O painel respondeu com uma página, não com os dados. Confira se ele está publicado para qualquer pessoa."); }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PanelException(request.Method == HttpMethod.Post ? "O painel não respondeu a tempo. Confira nele se a mudança foi feita antes de pedir de novo." : "O painel não respondeu. Tenta de novo daqui a pouco.");
        }
    }
}
