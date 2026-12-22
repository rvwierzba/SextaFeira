using System.Text.Json;
using ModelContextProtocol.Authentication;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>Guarda os tokens OAuth de um servidor MCP em disco para não pedir login a cada reinício. Os serviços do Google dividem o mesmo arquivo.</summary>
internal sealed class FileTokenCache(string path) : ITokenCache
{
    private static readonly object Lock = new();

    public ValueTask<TokenContainer?> GetTokensAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Read());

    public ValueTask StoreTokensAsync(TokenContainer tokens, CancellationToken cancellationToken)
    {
        // Ao renovar, o Google não repete o token de renovação: perdê-lo custaria um login novo a cada hora.
        if (string.IsNullOrEmpty(tokens.RefreshToken)) tokens.RefreshToken = Read()?.RefreshToken;
        WriteFile(path, JsonSerializer.Serialize(tokens));
        return ValueTask.CompletedTask;
    }

    private TokenContainer? Read()
    {
        lock (Lock)
        {
            try { return File.Exists(path) ? JsonSerializer.Deserialize<TokenContainer>(File.ReadAllText(path)) : null; }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>Só o dono do processo lê, e nunca fica pela metade.</summary>
    internal static void WriteFile(string path, string text)
    {
        lock (Lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.Delete(temp);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(temp, options)) writer.Write(text);
            File.Move(temp, path, true);
        }
    }
}
