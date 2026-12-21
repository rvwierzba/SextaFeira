using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>
/// Controle do computador principal: abrir programas do menu Iniciar, música/volume e estado da máquina.
/// O modelo nunca passa comandos nem caminhos: só um nome, comparado com a lista de programas instalados.
/// </summary>
public static partial class ComputerTools
{
    public static IEnumerable<ITool> Create()
    {
        yield return new FunctionTool("builtin", "system_status", "Estado do computador principal: bateria, memória e disco.", FunctionTool.NoParams,
            (_, _, _) => Task.FromResult(SystemStatus()));

        if (!OperatingSystem.IsWindows()) yield break;

        yield return new FunctionTool("builtin", "open_app",
            "Abre um programa instalado no computador pelo nome (ex.: Spotify, Calculadora, Word, VS Code).",
            """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}""",
            (a, _, ct) => OpenAppAsync(a.Required("name"), ct));

        yield return new FunctionTool("builtin", "media_control",
            "Controla a música/vídeo tocando e o volume do computador.",
            """{"type":"object","properties":{"action":{"type":"string","enum":["play_pause","next","previous","volume_up","volume_down","mute"]},"steps":{"type":"integer","description":"para volume: passos de 2% (padrão 5)"}},"required":["action"]}""",
            (a, _, _) => Task.FromResult(OperatingSystem.IsWindows() ? Media(a.Required("action"), a.Int("steps") ?? 5) : "Erro: só no Windows."));
    }

    // ── Programas ────────────────────────────────────────────────────────────

    public sealed record StartApp(string Name, string AppID);

    private static async Task<string> OpenAppAsync(string name, CancellationToken ct)
    {
        var apps = await StartAppsAsync(ct);
        var app = BestMatch(name, apps);
        if (app == null)
        {
            var first = WakeWord.Normalize(name).Split(' ')[0];
            var similar = apps.Where(x => first.Length > 2 && WakeWord.Normalize(x.Name).Contains(first[..3])).Take(5).Select(x => x.Name).ToList();
            return $"Erro: não achei '{name}' entre os programas instalados.{(similar.Count > 0 ? $" Parecidos: {string.Join(", ", similar)}." : "")}";
        }
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add($"shell:AppsFolder\\{app.AppID}");
        using var _ = Process.Start(psi);
        return $"Abri {app.Name}.";
    }

    public static StartApp? BestMatch(string name, IReadOnlyList<StartApp> apps)
    {
        var wanted = WakeWord.Normalize(name);
        if (wanted.Length < 2) return null;
        if (Aliases.TryGetValue(wanted, out var alias)) wanted = alias;
        var candidates = apps.Select(a => (App: a, Name: WakeWord.Normalize(a.Name)))
            .Where(x => !x.Name.Contains("uninstall") && !x.Name.Contains("desinstalar")).ToList();
        return candidates.FirstOrDefault(x => x.Name == wanted).App
            ?? candidates.Where(x => $"{x.Name} ".StartsWith(wanted + " ")).OrderBy(x => x.Name.Length).FirstOrDefault().App
            ?? candidates.Where(x => $" {x.Name} ".Contains($" {wanted} ")).OrderBy(x => x.Name.Length).FirstOrDefault().App;
    }

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["vs code"] = "visual studio code", ["vscode"] = "visual studio code", ["chrome"] = "google chrome", ["edge"] = "microsoft edge",
        ["navegador"] = "microsoft edge", ["explorador de arquivos"] = "file explorer", ["explorer"] = "file explorer",
    };

    private static async Task<IReadOnlyList<StartApp>> StartAppsAsync(CancellationToken ct)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
                     "[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress @(Get-StartApps | Select-Object Name,AppID)" })
            psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi)!;
        var json = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return JsonSerializer.Deserialize<List<StartApp>>(json) ?? [];
    }

    // ── Mídia ────────────────────────────────────────────────────────────────

    [SupportedOSPlatform("windows")]
    private static string Media(string action, int steps)
    {
        (byte Key, int Times, string Done)? cmd = action switch
        {
            "play_pause" => (0xB3, 1, "Alternei entre tocar e pausar."),
            "next" => (0xB0, 1, "Pulei para a próxima."),
            "previous" => (0xB1, 1, "Voltei para a anterior."),
            "volume_up" => (0xAF, Math.Clamp(steps, 1, 50), "Aumentei o volume."),
            "volume_down" => (0xAE, Math.Clamp(steps, 1, 50), "Diminuí o volume."),
            "mute" => (0xAD, 1, "Alternei o mudo."),
            _ => null,
        };
        if (cmd is not { } c) return "Erro: ação desconhecida.";
        for (var i = 0; i < c.Times; i++) { KeyEvent(c.Key, 0, 0, 0); KeyEvent(c.Key, 0, 2, 0); }
        return c.Done;
    }

    [DllImport("user32.dll", EntryPoint = "keybd_event")]
    private static extern void KeyEvent(byte key, byte scan, uint flags, nuint extra);

    // ── Estado ───────────────────────────────────────────────────────────────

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
