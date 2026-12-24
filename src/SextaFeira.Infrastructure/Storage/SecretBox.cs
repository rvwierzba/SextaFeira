using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SextaFeira.Infrastructure.Storage;

/// <summary>Cifra as chaves antes de irem para o disco. No Android, a senha da cifra fica no cofre do sistema.</summary>
public interface ISecretBox
{
    byte[] Seal(byte[] plain);
    /// <summary>Dá <see cref="CryptographicException"/> se o conteúdo foi mexido ou é de outra instalação.</summary>
    byte[] Open(byte[] sealedData);
}

public static partial class SecretText
{
    private const string Mark = "cifrado:";

    public static string Seal(this ISecretBox box, string plain) =>
        plain.Length == 0 || IsSealed(plain) ? plain : Mark + Base64Url.EncodeToString(box.Seal(Encoding.UTF8.GetBytes(plain)));

    /// <summary>Nulo se não deu para abrir. Texto que nunca foi cifrado volta como está.</summary>
    public static string? Open(this ISecretBox box, string text)
    {
        if (!IsSealed(text)) return text;
        try { return Encoding.UTF8.GetString(box.Open(Base64Url.DecodeFromChars(text.AsSpan(Mark.Length)))); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    /// <summary>Um arquivo JSON com as chaves abertas, para a cópia de segurança, que tem a própria senha e vai para outro computador.</summary>
    public static string OpenAll(this ISecretBox box, string json) =>
        Sealed().Replace(json, m => JsonSerializer.Serialize(box.Open(m.Groups[1].Value) ?? ""));

    public static bool IsSealed(string text) => text.StartsWith(Mark, StringComparison.Ordinal);

    [GeneratedRegex("\"(cifrado:[A-Za-z0-9_-]+)\"")]
    private static partial Regex Sealed();
}

/// <summary>Senha da cifra num arquivo ao lado, que só o dono lê e não entra em cópia nenhuma. Protege quem vir só as configurações, não de quem já controla o computador.</summary>
public sealed class FileSecretBox(string path) : ISecretBox
{
    public const string FileName = "chave-local";
    private const int Nonce = 12, Tag = 16;
    private readonly Lazy<byte[]> _key = new(() => LoadOrCreate(path));

    public static FileSecretBox In(string folder) => new(Path.Combine(folder, FileName));

    public byte[] Seal(byte[] plain)
    {
        var (nonce, data, tag) = (RandomNumberGenerator.GetBytes(Nonce), new byte[plain.Length], new byte[Tag]);
        using var aes = new AesGcm(_key.Value, Tag);
        aes.Encrypt(nonce, plain, data, tag);
        return [.. nonce, .. tag, .. data];
    }

    public byte[] Open(byte[] sealedData)
    {
        if (sealedData.Length < Nonce + Tag) throw new CryptographicException("curto demais");
        var plain = new byte[sealedData.Length - Nonce - Tag];
        using var aes = new AesGcm(_key.Value, Tag);
        aes.Decrypt(sealedData.AsSpan(0, Nonce), sealedData.AsSpan(Nonce + Tag), sealedData.AsSpan(Nonce, Tag), plain);
        return plain;
    }

    private static byte[] LoadOrCreate(string path)
    {
        if (File.Exists(path) && File.ReadAllBytes(path) is { Length: 32 } saved) return saved;
        var key = RandomNumberGenerator.GetBytes(32);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(path, options);
        file.Write(key);
        return key;
    }
}
