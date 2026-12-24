using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace SextaFeira.Infrastructure.Storage;

/// <summary>
/// Cópia de tudo o que é da pessoa (contas conectadas, memória, conversas, regras), num arquivo que só abre com a senha dela.
/// Modelos e certificados ficam de fora: são baixados ou criados de novo.
/// </summary>
public static class BackupService
{
    public const int MinPassword = 10;
    public const long MaxBytes = 200_000_000;
    private const int Rounds = 600_000, Salt = 16, Nonce = 12, Tag = 16;
    private static readonly byte[] Magic = "SEXTA-FEIRA-1\n"u8.ToArray();
    private static readonly string[] Files = ["settings.json", "memory.json", "reminders.json", "lists.json", "learning.json", "experiences.json", "place.json", "rules.json", "tasks.json", "mcp.json", "connections.json"];
    private static readonly string[] Folders = ["conversations", "mcp-tokens"];
    private const string Waiting = "restaurar.zip";

    public static byte[] Create(string root, string password)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (var path in Files.Select(f => Path.Combine(root, f)).Concat(Folders.Select(f => Path.Combine(root, f)).Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.json"))).Where(File.Exists))
            {
                using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = zip.CreateEntry(Path.GetRelativePath(root, path).Replace('\\', '/')).Open();
                // A cifra daqui não abre em outro computador: a cópia leva o conteúdo aberto, dentro da senha dela.
                var text = new StreamReader(from).ReadToEnd();
                to.Write(Encoding.UTF8.GetBytes(SecretText.IsSealed(text) ? FileSecretBox.In(root).Open(text) ?? "" : Path.GetFileName(path) == "settings.json" ? FileSecretBox.In(root).OpenAll(text) : text));
            }
        var plain = memory.ToArray();
        var (salt, nonce, sealedData, tag) = (RandomNumberGenerator.GetBytes(Salt), RandomNumberGenerator.GetBytes(Nonce), new byte[plain.Length], new byte[Tag]);
        using var aes = new AesGcm(Key(password, salt), Tag);
        aes.Encrypt(nonce, plain, sealedData, tag, Magic);
        return [.. Magic, .. salt, .. nonce, .. tag, .. sealedData];
    }

    /// <summary>Confere a senha e o conteúdo, e deixa pronto para entrar no lugar quando ela reiniciar. Devolve o erro, ou nulo.</summary>
    public static string? Prepare(string root, byte[] backup, string password)
    {
        var head = Magic.Length + Salt + Nonce + Tag;
        if (backup.Length < head || !backup.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return "Este arquivo não é uma cópia de segurança da Sexta-Feira.";
        var data = backup.AsSpan(Magic.Length);
        var plain = new byte[backup.Length - head];
        try
        {
            using var aes = new AesGcm(Key(password, data[..Salt].ToArray()), Tag);
            aes.Decrypt(data.Slice(Salt, Nonce), data[(Salt + Nonce + Tag)..], data.Slice(Salt + Nonce, Tag), plain, Magic);
        }
        catch (CryptographicException) { return "Senha errada, ou o arquivo foi alterado."; }
        try
        {
            using var zip = new ZipArchive(new MemoryStream(plain));
            if (zip.Entries.Any(e => !Allowed(e.FullName)) || zip.Entries.Sum(e => e.Length) > MaxBytes * 5) return "A cópia tem arquivos que não reconheço. Não mexi em nada.";
        }
        catch (InvalidDataException) { return "A cópia está corrompida. Não mexi em nada."; }
        var temp = Path.Combine(root, Waiting + ".tmp");
        File.WriteAllBytes(temp, plain);
        File.Move(temp, Path.Combine(root, Waiting), true);
        return null;
    }

    /// <summary>Ao ligar, antes de qualquer leitura. O que havia aqui vai para uma pasta, não é apagado.</summary>
    public static bool ApplyWaiting(string root, DateTime now)
    {
        var file = Path.Combine(root, Waiting);
        if (!File.Exists(file)) return false;
        var kept = Path.Combine(root, $"antes-de-restaurar-{now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(kept);
        foreach (var name in Files.Where(f => File.Exists(Path.Combine(root, f)))) File.Move(Path.Combine(root, name), Path.Combine(kept, name));
        foreach (var name in Folders.Where(f => Directory.Exists(Path.Combine(root, f)))) Directory.Move(Path.Combine(root, name), Path.Combine(kept, name));
        using (var zip = ZipFile.OpenRead(file))
            foreach (var entry in zip.Entries.Where(e => Allowed(e.FullName)))
            {
                var target = Path.Combine(root, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        foreach (var name in Folders) Directory.CreateDirectory(Path.Combine(root, name));
        File.Delete(file);
        return true;
    }

    /// <summary>Só os nomes que ela mesma grava: "../x" ou um arquivo a mais recusam a cópia inteira.</summary>
    internal static bool Allowed(string name)
    {
        if (Files.Contains(name)) return true;
        var parts = name.Split('/');
        return parts.Length == 2 && Folders.Contains(parts[0]) && parts[1].EndsWith(".json", StringComparison.Ordinal) && parts[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !parts[1].Contains("..");
    }

    private static byte[] Key(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize()), salt, Rounds, HashAlgorithmName.SHA256, 32);
}
