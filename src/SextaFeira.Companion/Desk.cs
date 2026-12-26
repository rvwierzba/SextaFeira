using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using SextaFeira.Application.Agent;
using SextaFeira.Application.Agent.Pages;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Companion;

/// <param name="Id">Como o sistema abre este programa. Vem da lista dele, nunca da fala.</param>
public sealed record InstalledApp(string Name, string Id);

/// <summary>
/// Abre sites, programas e pastas, e controla a música. O que a pessoa disse só serve para escolher numa lista ou vira um
/// endereço https: nada vira comando.
/// </summary>
public sealed partial class Desk(Places places, SkillShelf skills)
{
    /// <summary>O último arquivo que ela criou, para "abre o documento".</summary>
    public string? LastMade { get; set; }

    /// <summary>A janela de navegador dentro dela. Falso: não deu, e a página abre no navegador da pessoa.</summary>
    public Func<string, CancellationToken, Task<bool>>? Window { get; set; }

    /// <summary>O que depende da conta da pessoa abre no navegador dela, onde ela já entrou.</summary>
    private async Task VisitAsync(string url, CancellationToken ct)
    {
        if (Window != null && !PageRules.Personal(url) && await Window(url, ct)) return;
        Start(url);
    }

    private static readonly Dictionary<string, (string Name, string Url)> Sites = new()
    {
        ["youtube"] = ("YouTube", "https://www.youtube.com"), ["google"] = ("Google", "https://www.google.com"), ["gmail"] = ("Gmail", "https://mail.google.com"),
        ["email"] = ("Gmail", "https://mail.google.com"), ["google drive"] = ("Google Drive", "https://drive.google.com"), ["drive"] = ("Google Drive", "https://drive.google.com"),
        ["google docs"] = ("Google Docs", "https://docs.google.com/document"), ["google documentos"] = ("Google Docs", "https://docs.google.com/document"), ["docs"] = ("Google Docs", "https://docs.google.com/document"),
        ["google planilhas"] = ("Google Planilhas", "https://docs.google.com/spreadsheets"), ["planilhas"] = ("Google Planilhas", "https://docs.google.com/spreadsheets"), ["google sheets"] = ("Google Planilhas", "https://docs.google.com/spreadsheets"),
        ["google agenda"] = ("Google Agenda", "https://calendar.google.com"), ["agenda"] = ("Google Agenda", "https://calendar.google.com"), ["google calendar"] = ("Google Agenda", "https://calendar.google.com"),
        ["google fotos"] = ("Google Fotos", "https://photos.google.com"), ["google maps"] = ("Google Maps", "https://maps.google.com"), ["maps"] = ("Google Maps", "https://maps.google.com"), ["mapa"] = ("Google Maps", "https://maps.google.com"),
        ["google tradutor"] = ("Google Tradutor", "https://translate.google.com"), ["tradutor"] = ("Google Tradutor", "https://translate.google.com"), ["google meet"] = ("Google Meet", "https://meet.google.com"), ["meet"] = ("Google Meet", "https://meet.google.com"),
        ["gemini"] = ("Gemini", "https://gemini.google.com"), ["google gemini"] = ("Gemini", "https://gemini.google.com"), ["claude"] = ("Claude", "https://claude.ai"), ["chatgpt"] = ("ChatGPT", "https://chatgpt.com"), ["chat gpt"] = ("ChatGPT", "https://chatgpt.com"),
        ["spotify"] = ("Spotify", "https://open.spotify.com"), ["linkedin"] = ("LinkedIn", "https://www.linkedin.com"), ["linked in"] = ("LinkedIn", "https://www.linkedin.com"),
        ["github"] = ("GitHub", "https://github.com"), ["git hub"] = ("GitHub", "https://github.com"), ["notion"] = ("Notion", "https://www.notion.so"), ["whatsapp"] = ("WhatsApp", "https://web.whatsapp.com"), ["zap"] = ("WhatsApp", "https://web.whatsapp.com"),
        ["instagram"] = ("Instagram", "https://www.instagram.com"), ["facebook"] = ("Facebook", "https://www.facebook.com"), ["netflix"] = ("Netflix", "https://www.netflix.com"), ["wikipedia"] = ("Wikipédia", "https://pt.wikipedia.org"),
    };

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["vs code"] = "visual studio code", ["vscode"] = "visual studio code", ["chrome"] = "google chrome", ["edge"] = "microsoft edge", ["navegador"] = "microsoft edge",
        ["explorador de arquivos"] = "file explorer", ["explorador"] = "file explorer", ["explorer"] = "file explorer", ["zap"] = "whatsapp", ["bloco de notas"] = "notepad", ["configuracoes"] = "settings",
    };

    // "globo.com", "https://exemplo.com.br/x". Só https e http: nada de file:, javascript: nem outros protocolos.
    [GeneratedRegex(@"^(?:(?<s>https?)://)?(?<rest>(?:[\p{L}\d](?:[\p{L}\d-]*[\p{L}\d])?\.)+\p{L}{2,24}(?::\d{1,5})?(?:[/?#]\S*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    internal static Uri? AsAddress(string said)
    {
        var text = Regex.Replace(said.Trim().TrimEnd('.', '!', '?'), @"\s+ponto\s+", ".", RegexOptions.IgnoreCase);
        return Address().Match(text) is { Success: true } m && Uri.TryCreate($"{(m.Groups["s"].Success ? m.Groups["s"].Value : "https")}://{m.Groups["rest"].Value}", UriKind.Absolute, out var uri) ? uri : null;
    }

    public async Task<CompanionReply> RunAsync(ComputerOrder order, CancellationToken ct) => order.Action switch
    {
        ComputerActions.Open => await OpenAsync(order.What, ct),
        ComputerActions.Music => await MusicAsync(order.What, ct),
        ComputerActions.Media => await MediaAsync(order.What, order.Steps, ct),
        ComputerActions.Folder => MakeFolder(order),
        ComputerActions.Skills => new(true, skills.Describe()),
        _ => new(false, "O ajudante não conhece esse pedido. Feche e abra o ajudante para atualizar."),
    };

    private async Task<CompanionReply> OpenAsync(string what, CancellationToken ct)
    {
        if (what.Length > 2000) return new(false, "Esse endereço é grande demais.");
        if (AsAddress(what) is { } uri) { await VisitAsync(uri.AbsoluteUri, ct); return new(true, $"Abri {uri.Host}."); }
        var name = WakeWord.Normalize(what);
        if (name is "documento" or "arquivo" or "imagem" or "foto" or "relatorio" or "planilha" or "pdf" or "ele" or "ela" or "ultimo documento" or "ultimo arquivo")
        {
            if (LastMade is not { } made || !File.Exists(made)) return new(false, "Não tenho nenhum arquivo recente meu para abrir.");
            Start(made);
            return new(true, "Abri.");
        }
        var onlySite = name.StartsWith("site ");
        if (onlySite) name = Regex.Replace(name, "^site (d[aeo] )?", "");
        var apps = onlySite ? [] : await AppsAsync(ct);
        if (Match(name, apps, exact: true) is { } same) return Launch(same);
        if (Sites.TryGetValue(name, out var site)) { await VisitAsync(site.Url, ct); return new(true, $"Abri o {site.Name}."); }
        if (!onlySite && name.Length > 0 && places.Find(name) is { } folder && (name.StartsWith("pasta ") || Directory.Exists(folder.Path)))
        {
            Directory.CreateDirectory(folder.Path);
            Start(folder.Path);
            return new(true, $"Abri: {folder.Label}.");
        }
        if (Match(name, apps, exact: false) is { } app) return Launch(app);
        return new(false, $"Não achei {what.Trim()} entre os programas, os sites que conheço e as suas pastas. Se for um site, me diz o endereço, como globo ponto com.");
    }

    private async Task<CompanionReply> MusicAsync(string what, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(what) || what.Length > 200) return new(false, "Me diz o que você quer ouvir.");
        var query = Uri.EscapeDataString(what.Trim());
        if (Match("spotify", await AppsAsync(ct), exact: true) != null)
        {
            Start("spotify:search:" + query);
            return new(true, $"Abri {what.Trim()} no Spotify. É só dar o play.");
        }
        await VisitAsync("https://www.youtube.com/results?search_query=" + query, ct);
        return new(true, $"Procurei {what.Trim()} no YouTube. É só escolher.");
    }

    private CompanionReply MakeFolder(ComputerOrder order)
    {
        if (Places.SafeName(order.What).Length == 0) return new(false, "Me diz o nome da pasta.");
        if (places.Find(order.Place) is null) return new(false, $"Não achei a pasta {order.Place}. Posso criar em Documentos, Downloads, Imagens ou na Área de Trabalho.");
        return places.MakeFolder(order.What, order.Place) switch
        {
            { Created: true } made => new(true, $"Criei a pasta {Path.GetFileName(made.Path)}. Ficou aqui: {made.Label}."),
            { } old => new(true, $"A pasta {Path.GetFileName(old.Path)} já existe. Fica aqui: {old.Label}."),
            _ => new(false, "Não consegui criar essa pasta com esse nome."),
        };
    }

    // ── Programas ────────────────────────────────────────────────────────────

    private (DateTime At, IReadOnlyList<InstalledApp> List)? _apps;

    public async Task<IReadOnlyList<InstalledApp>> AppsAsync(CancellationToken ct)
    {
        if (_apps is { } known && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(10)) return known.List;
        IReadOnlyList<InstalledApp> list = OperatingSystem.IsWindows() ? await WindowsAppsAsync(ct) : OperatingSystem.IsMacOS() ? MacApps() : LinuxApps();
        if (list.Count > 0) _apps = (DateTime.UtcNow, list);
        return list;
    }

    private static async Task<IReadOnlyList<InstalledApp>> WindowsAppsAsync(CancellationToken ct)
    {
        var run = await Shell.RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
            "[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress @(Get-StartApps | Select-Object Name,@{n='Id';e={$_.AppID}})"], Path.GetTempPath(), ct, TimeSpan.FromSeconds(20));
        try { return run.Ok ? JsonSerializer.Deserialize<List<InstalledApp>>(run.Output) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private static List<InstalledApp> MacApps() =>
        new[] { "/Applications", "/System/Applications", "/System/Applications/Utilities", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") }
            .Where(Directory.Exists).SelectMany(d => Directory.EnumerateDirectories(d, "*.app")).Select(p => new InstalledApp(Path.GetFileNameWithoutExtension(p), p)).ToList();

    private static List<InstalledApp> LinuxApps()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var found = new List<InstalledApp>();
        foreach (var dir in new[] { "/usr/share/applications", "/var/lib/flatpak/exports/share/applications", "/var/lib/snapd/desktop/applications", Path.Combine(home, ".local/share/applications") }.Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(dir, "*.desktop"))
            {
                var lines = File.ReadLines(file).Take(200).ToList();
                if (!lines.Contains("NoDisplay=true") && lines.FirstOrDefault(l => l.StartsWith("Name=", StringComparison.Ordinal)) is { } name) found.Add(new(name[5..], Path.GetFileNameWithoutExtension(file)));
            }
        return found;
    }

    internal static InstalledApp? Match(string said, IReadOnlyList<InstalledApp> apps, bool exact)
    {
        var wanted = WakeWord.Normalize(said);
        if (wanted.Length < 2) return null;
        var other = Aliases.GetValueOrDefault(wanted, wanted);
        var options = apps.Select(a => (App: a, Name: WakeWord.Normalize(a.Name))).Where(x => !x.Name.Contains("uninstall") && !x.Name.Contains("desinstalar")).ToList();
        if (options.FirstOrDefault(x => x.Name == wanted || x.Name == other).App is { } same) return same;
        return exact ? null
            : options.Where(x => $"{x.Name} ".StartsWith(other + " ")).OrderBy(x => x.Name.Length).FirstOrDefault().App
              ?? options.Where(x => $" {x.Name} ".Contains($" {other} ")).OrderBy(x => x.Name.Length).FirstOrDefault().App;
    }

    private static CompanionReply Launch(InstalledApp app)
    {
        var (file, args) = OperatingSystem.IsWindows() ? ("explorer.exe", new[] { $"shell:AppsFolder\\{app.Id}" })
            : OperatingSystem.IsMacOS() ? ("open", [app.Id]) : ("gtk-launch", [app.Id]);
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var started = Process.Start(psi);
        return new(true, $"Abri {app.Name}.");
    }

    /// <summary>Um endereço https ou um arquivo dela, no programa padrão do sistema.</summary>
    private static void Start(string target)
    {
        if (OperatingSystem.IsWindows()) { using var shell = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return; }
        var psi = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
        psi.ArgumentList.Add(target);
        using var opened = Process.Start(psi);
    }

    // ── Música e volume ──────────────────────────────────────────────────────

    private static async Task<CompanionReply> MediaAsync(string action, int steps, CancellationToken ct)
    {
        steps = Math.Clamp(steps == 0 ? 5 : steps, 1, 50); // cada passo: 2%
        var done = action switch
        {
            "play_pause" => "Pronto.", "next" => "Pulei para a próxima.", "previous" => "Voltei para a anterior.",
            "volume_up" => "Aumentei o volume.", "volume_down" => "Diminuí o volume.", "mute" => "Pronto.", _ => null,
        };
        if (done == null) return new(false, "Não conheço esse controle.");
        if (OperatingSystem.IsWindows())
        {
            byte key = action switch { "play_pause" => 0xB3, "next" => 0xB0, "previous" => 0xB1, "volume_up" => 0xAF, "volume_down" => 0xAE, _ => 0xAD };
            Press(key, action.StartsWith("volume") ? steps : 1);
            return new(true, done);
        }
        var (file, args) = OperatingSystem.IsMacOS() ? ("osascript", new[] { "-e", action switch
            {
                "play_pause" => "tell application \"Spotify\" to playpause", "next" => "tell application \"Spotify\" to next track", "previous" => "tell application \"Spotify\" to previous track",
                "volume_up" => $"set volume output volume ((output volume of (get volume settings)) + {steps * 2})", "volume_down" => $"set volume output volume ((output volume of (get volume settings)) - {steps * 2})",
                _ => "set volume output muted (not (output muted of (get volume settings)))",
            } })
            : action switch
            {
                "play_pause" => ("playerctl", ["play-pause"]), "next" => ("playerctl", ["next"]), "previous" => ("playerctl", ["previous"]),
                "volume_up" => ("pactl", ["set-sink-volume", "@DEFAULT_SINK@", $"+{steps * 2}%"]), "volume_down" => ("pactl", ["set-sink-volume", "@DEFAULT_SINK@", $"-{steps * 2}%"]),
                _ => ("pactl", ["set-sink-mute", "@DEFAULT_SINK@", "toggle"]),
            };
        try { return (await Shell.RunAsync(file, args, Path.GetTempPath(), ct, TimeSpan.FromSeconds(10))).Ok ? new(true, done) : new(false, "O sistema não aceitou esse controle."); }
        catch (System.ComponentModel.Win32Exception) { return new(false, $"Falta instalar o programa {file} neste computador."); }
    }

    [SupportedOSPlatform("windows")]
    private static void Press(byte key, int times) { for (var i = 0; i < times; i++) { KeyEvent(key, 0, 0, 0); KeyEvent(key, 0, 2, 0); } }

    [DllImport("user32.dll", EntryPoint = "keybd_event")]
    private static extern void KeyEvent(byte key, byte scan, uint flags, nuint extra);
}
