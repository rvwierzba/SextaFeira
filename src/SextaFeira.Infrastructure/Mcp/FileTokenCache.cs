using System.Text.Json;
using ModelContextProtocol.Authentication;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>Guarda os tokens OAuth de um servidor MCP em disco para não pedir login a cada reinício. Os serviços do Google dividem o mesmo arquivo.</summary>
internal sealed class FileTokenCache(string path, SecretFiles files) : ITokenCache
{
    public ValueTask<TokenContainer?> GetTokensAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Read());

    public ValueTask StoreTokensAsync(TokenContainer tokens, CancellationToken cancellationToken)
    {
        // Ao renovar, o Google não repete o token de renovação: perdê-lo custaria um login novo a cada hora.
        if (string.IsNullOrEmpty(tokens.RefreshToken)) tokens.RefreshToken = Read()?.RefreshToken;
        files.Write(path, JsonSerializer.Serialize(tokens));
        return ValueTask.CompletedTask;
    }

    private TokenContainer? Read()
    {
        try { return files.Read(path) is { } text ? JsonSerializer.Deserialize<TokenContainer>(text) : null; }
        catch (JsonException) { return null; }
    }
}
