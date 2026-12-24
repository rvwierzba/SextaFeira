using System.Text.RegularExpressions;

namespace SextaFeira.Companion;

/// <summary>Sobe a versão do aplicativo: é a mudança dela na main que faz o GitHub gerar o APK novo.</summary>
public static partial class AppRelease
{
    public const string Project = "src/SextaFeira.Android/SextaFeira.Android.csproj", Changes = ".agents/CHANGELOG.md";

    [GeneratedRegex(@"<ApplicationDisplayVersion>(\d+)\.(\d+)\.(\d+)</ApplicationDisplayVersion>")] private static partial Regex Shown();
    [GeneratedRegex(@"<ApplicationVersion>\d+</ApplicationVersion>")] private static partial Regex Code();
    [GeneratedRegex(@"^## ", RegexOptions.Multiline)] private static partial Regex Entry();

    /// <summary>A versão nova, ou nulo se o projeto não tem aplicativo.</summary>
    public static string? Bump(string root, string summary, DateTime today)
    {
        var (project, changes) = (Path.Combine(root, Project), Path.Combine(root, Changes));
        if (!File.Exists(project) || !File.Exists(changes)) return null;
        var (code, log) = (File.ReadAllText(project), File.ReadAllText(changes));
        if (Shown().Match(code) is not { Success: true } m || !Code().IsMatch(code) || Entry().Match(log) is not { Success: true } first) return null;
        var (a, b, c) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value) + 1);
        if (c > 99) (b, c) = (b + 1, 0);
        var version = $"{a}.{b}.{c}";
        var line = log.Contains("\r\n") ? "\r\n" : "\n";
        File.WriteAllText(project, Code().Replace(Shown().Replace(code, $"<ApplicationDisplayVersion>{version}</ApplicationDisplayVersion>"), $"<ApplicationVersion>{a * 10000 + b * 100 + c}</ApplicationVersion>"));
        File.WriteAllText(changes, log.Insert(first.Index, $"## [Android {version}] - {today:yyyy-MM-dd}{line}{line}- {summary.ReplaceLineEndings(" ").Trim()}{line}{line}"));
        return version;
    }
}
