using System.Runtime.InteropServices;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// O que ela faz no computador da pessoa, sempre pelo ajudante e só a pedido de um aparelho com a chave dele: abrir sites,
/// programas e pastas, música, criar pastas, documentos e imagens. São escolhidas pelo código, a partir da fala: o modelo não as vê,
/// então um texto lido na internet não consegue usá-las.
/// </summary>
public sealed class ComputerTools(IComputerBridge bridge, ConnectionService connections, SpotifyPlayer spotify, LinkedInPoster linkedin, SiteFinder sites) : IToolProvider
{
    private const string Source = "computer";
    private IReadOnlyList<ITool>? _tools;

    /// <summary>Para "abre o documento" quando o último foi para o Drive.</summary>
    public string? LastLink { get; set; }

    public IReadOnlyList<ITool> GetTools() => _tools ??= [.. Create()];

    private static string Schema(params string[] names) => JsonSerializer.Serialize(new { type = "object", properties = names.ToDictionary(n => n, _ => new { type = "string" }) });

    private IEnumerable<ITool> Create()
    {
        yield return new FunctionTool(Source, "open_on_computer", PhoneTools.OpenHelp, PhoneTools.OpenArgs, (a, c, ct) => OpenAsync(c, a.Required("what"), a.Str("url"), ct))
            { AnswersDirectly = true, Hidden = true, ForCapable = true, Refuses = c => c.Show == null ? bridge.RefuseComputer(c.CompanionKey) : null };

        yield return new FunctionTool(Source, "play_music", PhoneTools.PlayHelp, PhoneTools.PlayArgs, async (a, c, ct) =>
        {
            var query = a.Required("query");
            if (await spotify.PlayAsync(query, ct) is { Handled: true } played) return played.Text;
            return bridge.RefuseComputer(c.CompanionKey) ?? await Order(c, new(ComputerActions.Music, query), ct);
        }) { AnswersDirectly = true, Hidden = true, ForCapable = true };

        // O Spotify conectado obedece de qualquer aparelho; sem ele, só o ajudante mexe na música do computador.
        yield return new FunctionTool(Source, "media_control", PhoneTools.MediaHelp, PhoneTools.MediaArgs, async (a, c, ct) =>
        {
            var (action, steps) = (a.Required("action"), a.Int("steps") ?? 0);
            if (await spotify.DoAsync(action, steps * 2, ct)) return "Pronto.";
            return bridge.RefuseComputer(c.CompanionKey) ?? await Order(c, new(ComputerActions.Media, action, Steps: steps), ct);
        }) { AnswersDirectly = true, Hidden = true, ForCapable = true };
        yield return Hidden("make_folder", "Cria uma pasta.", ["name", "place"], (a, c, ct) => Order(c, new(ComputerActions.Folder, a.Required("name"), a.Str("place") ?? ""), ct));
        yield return Hidden("list_skills", "Diz quais skills a pessoa instalou.", [], (_, c, ct) => Order(c, new(ComputerActions.Skills), ct));

        yield return Hidden("create_document", "Pesquisa e escreve um documento.", ["request"], (a, c, ct) => Make(c, MakeJob.Document, a.Required("request"), ct));
        yield return Hidden("create_image", "Gera uma imagem.", ["request"], (a, c, ct) => Make(c, MakeJob.Image, a.Required("request"), ct));

        yield return new FunctionTool(Source, "linkedin_post", "Publica um texto no LinkedIn do usuário.", Schema("text"), async (a, c, ct) =>
        {
            var text = a.Required("text");
            if (text.Length > LinkedInPoster.MaxText) return "Erro: o LinkedIn aceita até três mil letras. Encurta o texto e me pede de novo.";
            if (await linkedin.PostAsync(text, ct) is { } said) return said;
            // Sem conexão, a própria pessoa publica, com o texto já escrito.
            var opened = await bridge.ComputerAsync(c.CompanionKey, new(ComputerActions.Open, LinkedInPoster.ShareUrl(text)), ct);
            return opened.Ok ? "Abri o LinkedIn com o texto. Confere e clica em publicar." : opened.Text;
        })
        { AnswersDirectly = true, Refuses = c => bridge.RefuseComputer(c.CompanionKey), Topics = ["linkedin", "linked"], Asks = a => new("publicar no seu LinkedIn", [new("texto", a.Str("text") ?? "")]) };
    }

    private FunctionTool Hidden(string name, string description, string[] fields, Func<JsonElement, ToolContext, CancellationToken, Task<string>> run) =>
        new(Source, name, description, Schema(fields), run) { AnswersDirectly = true, Hidden = true, Refuses = c => bridge.RefuseComputer(c.CompanionKey) };

    private async Task<string> OpenAsync(ToolContext c, string what, string? url, CancellationToken ct)
    {
        if (bridge.RefuseComputer(c.CompanionKey) is { } refused)
        {
            // Sem o ajudante não dá para abrir programas, mas uma página o próprio navegador abre.
            var alone = await sites.FindAsync(what, url, ct);
            if (c.Show == null || !alone.Sure && SiteFinder.Clean(what) == what.Trim() && url == null) return refused;
            c.Show(alone.Url, SiteFinder.Clean(what));
            return PhoneTools.Opened(SiteFinder.Clean(what), alone);
        }
        if (LastLink != null && WakeWord.Normalize(what) is "documento" or "arquivo" or "planilha" or "ele" or "ela") return await Order(c, new(ComputerActions.Open, LastLink ?? what), ct);
        // Uma busca ou um mapa já vem com o endereço inteiro.
        var deep = url != null && Uri.TryCreate(url, UriKind.Absolute, out var given) && given.PathAndQuery.Length > 1;
        if (!deep)
        {
            var reply = await bridge.ComputerAsync(c.CompanionKey, new(ComputerActions.Open, what), ct);
            if (reply.Ok || !reply.Text.StartsWith("Não achei", StringComparison.Ordinal)) return reply.Text;
        }
        // O ajudante só conhece os programas daqui e alguns sites.
        var site = await sites.FindAsync(what, url, ct);
        var opened = await bridge.ComputerAsync(c.CompanionKey, new(ComputerActions.Open, site.Url), ct);
        return opened.Ok ? PhoneTools.Opened(SiteFinder.Clean(what), site) : opened.Text;
    }

    private async Task<string> Order(ToolContext c, ComputerOrder order, CancellationToken ct) => (await bridge.ComputerAsync(c.CompanionKey, order, ct)).Text;

    private async Task<string> Make(ToolContext c, string kind, string said, CancellationToken ct)
    {
        var read = MakeRequest.Read(said);
        if (read.Drive && !connections.IsConnected("drive"))
        {
            connections.Show(ServiceCatalog.Google);
            return "Para guardar no Google Drive falta entrar na sua conta. Abri a janela do Google: clica em entrar e me pede de novo.";
        }
        LastLink = null; // "abre o documento" passa a ser este
        // As falas anteriores só vão junto quando o pedido depende delas.
        var request = MakeRequest.NeedsEarlier(said) && c.UserText.Length > said.Length ? $"{said}\n(Falas anteriores da pessoa: {c.UserText})" : said;
        var reply = await bridge.MakeAsync(c.CompanionKey, c.DeviceId, new(Guid.NewGuid().ToString("N")[..8], kind, request, read.Format, read.Place, read.Maker, read.Drive), ct);
        if (!reply.Ok && reply.Text.Contains("janela de serviços")) connections.Show();
        return reply.Text;
    }

    // ── Estado da máquina onde ela roda ──────────────────────────────────────

    public static ITool StatusTool() => new FunctionTool("builtin", "system_status", "Estado do computador principal: bateria, memória e disco.", FunctionTool.NoParams, (_, _, _) => Task.FromResult(SystemStatus()));

    private static string SystemStatus()
    {
        var parts = new List<string>();
        if (OperatingSystem.IsWindows() && GetSystemPowerStatus(out var p) && p.Percent <= 100)
            parts.Add($"Bateria: {p.Percent}% ({(p.AcLine == 1 ? "na tomada" : "fora da tomada")}).");
        var mem = GC.GetGCMemoryInfo();
        if (mem.TotalAvailableMemoryBytes > 0)
            parts.Add($"Memória em uso: {100.0 * mem.MemoryLoadBytes / mem.TotalAvailableMemoryBytes:0}% de {mem.TotalAvailableMemoryBytes / 1e9:0} GB.");
        var root = Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } r ? r : "/";
        var disk = new DriveInfo(root);
        parts.Add($"Disco {disk.Name}: {disk.AvailableFreeSpace / 1e9:0} GB livres de {disk.TotalSize / 1e9:0} GB.");
        return string.Join(" ", parts);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte AcLine; public byte Flag; public byte Percent; public byte Saver; public int Life; public int FullLife; }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
