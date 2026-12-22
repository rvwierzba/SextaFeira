using SextaFeira.Application.Agent;

namespace SextaFeira.Companion;

/// <summary>
/// Onde ela pode criar coisas: as pastas pessoais e o que está dentro delas. Só cria: nunca apaga, move nem grava por cima.
/// </summary>
public sealed class Places(string? home = null)
{
    private const string Own = "Sexta-feira";

    private static readonly (string[] Said, string Label, Environment.SpecialFolder? Folder, string Name)[] Known =
    [
        (["documentos", "meus documentos", "documents"], "Documentos", Environment.SpecialFolder.MyDocuments, "Documents"),
        (["area de trabalho", "desktop", "tela inicial"], "Área de Trabalho", Environment.SpecialFolder.DesktopDirectory, "Desktop"),
        (["downloads", "download"], "Downloads", null, "Downloads"),
        (["imagens", "fotos", "minhas imagens", "pictures"], "Imagens", Environment.SpecialFolder.MyPictures, "Pictures"),
        (["musicas", "minhas musicas"], "Músicas", Environment.SpecialFolder.MyMusic, "Music"),
        (["videos", "meus videos"], "Vídeos", Environment.SpecialFolder.MyVideos, "Videos"),
    ];

    /// <summary>Achar a pasta pelo que a pessoa disse. Vazio = a pasta dela, em Documentos. Nulo = não existe.</summary>
    public (string Path, string Label)? Find(string said)
    {
        var wanted = WakeWord.Normalize(said);
        wanted = System.Text.RegularExpressions.Regex.Replace(wanted, "^pasta (?:d[aeo]s? )?", ""); // "pasta de downloads", "pasta Viagem"
        if (wanted.Length == 0 || wanted == "sexta feira") return (Path.Combine(At(Known[0]), Own), $"pasta {Own}, em Documentos");
        foreach (var k in Known) if (k.Said.Contains(wanted)) return (At(k), k.Label);
        foreach (var k in Known.Take(3).Append(Known[3]))
            foreach (var root in new[] { At(k), Path.Combine(At(k), Own) }.Where(Directory.Exists))
                if (Folders(root).FirstOrDefault(d => WakeWord.Normalize(d.Name) == wanted) is { } found) return (found.FullName, $"pasta {found.Name}, em {k.Label}");
        return null;
    }

    private static IEnumerable<DirectoryInfo> Folders(string root) => new DirectoryInfo(root)
        .EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint });

    private string At((string[] Said, string Label, Environment.SpecialFolder? Folder, string Name) place)
    {
        if (home != null) return Path.Combine(home, place.Name);
        if (place.Folder is { } f && Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify) is { Length: > 0 } real) return real;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), place.Name);
    }

    public (bool Created, string Path, string Label)? MakeFolder(string name, string place)
    {
        if (SafeName(name) is not { Length: > 0 } safe || Find(place) is not { } at) return null;
        var path = Path.Combine(at.Path, safe);
        if (Directory.Exists(path)) return (false, path, at.Label);
        if (File.Exists(path)) return null;
        Directory.CreateDirectory(path);
        return (true, path, at.Label);
    }

    /// <summary>Grava num arquivo novo. Se o nome já existe, ganha um número.</summary>
    public static async Task<string> SaveAsync(string folder, string name, string extension, byte[] content, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var safe = SafeName(name) is { Length: > 0 } s ? s : "Documento";
        for (var n = 1; ; n++)
        {
            var path = Path.Combine(folder, $"{safe}{(n == 1 ? "" : $" ({n})")}.{extension}");
            try
            {
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                await file.WriteAsync(content, ct);
                return path;
            }
            catch (IOException) when (File.Exists(path) && n < 1000) { }
        }
    }

    /// <summary>Um nome só, sem caminho: "../x", "C:\x" e nomes reservados do Windows não passam.</summary>
    internal static string SafeName(string name)
    {
        var clean = new string(name.Normalize().Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? ' ' : c).ToArray());
        clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (clean.Length > 80) clean = clean[..80].TrimEnd('.', ' ');
        var stem = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        var reserved = stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]);
        return reserved ? "_" + clean : clean;
    }
}
