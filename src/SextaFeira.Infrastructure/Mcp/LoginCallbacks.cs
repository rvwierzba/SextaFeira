using System.Collections.Concurrent;
using System.Web;
using ModelContextProtocol.Authentication;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// Liga o retorno do login (GET /oauth/callback) à conexão que está esperando. O <c>state</c> aleatório garante
/// que só o login que ela mesma abriu é aceito.
/// </summary>
public sealed class LoginCallbacks
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<AuthorizationResult>> _waiting = new();

    public async Task<AuthorizationResult> WaitAsync(Uri authorizationUri, CancellationToken ct)
    {
        var state = HttpUtility.ParseQueryString(authorizationUri.Query)["state"]
            ?? throw new InvalidOperationException("O serviço não enviou o código de segurança do login.");
        var done = new TaskCompletionSource<AuthorizationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[state] = done;
        try { return await done.Task.WaitAsync(ct); }
        finally { _waiting.TryRemove(state, out _); }
    }

    /// <summary>Retorna false se ninguém esperava por este login.</summary>
    public bool Complete(string? state, string? code, string? iss, string? error)
    {
        if (string.IsNullOrEmpty(state) || !_waiting.TryRemove(state, out var done)) return false;
        return string.IsNullOrEmpty(code)
            ? done.TrySetException(new InvalidOperationException(error == "access_denied" ? "o login foi recusado." : $"o login falhou ({error ?? "sem código"})."))
            : done.TrySetResult(new AuthorizationResult { Code = code, State = state, Iss = iss });
    }
}
